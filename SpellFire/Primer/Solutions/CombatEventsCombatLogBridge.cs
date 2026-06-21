using System;
using System.Globalization;
using System.Linq;
using SpellFire.Primer;
using SpellFire.Well.Lua;
using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Maps CLEU damage lines to <c>damage_in</c> / <c>damage_out</c> in combat_events.jsonl.
	/// Uses <see cref="LuaEventListener.TryBind"/> so training solutions that already bound the same keys keep ownership.
	/// </summary>
	internal static class CombatEventsCombatLogBridge
	{
		private static readonly string[] DamageSubeventKeys =
		{
			"SPELL_DAMAGE",
			"SPELL_PERIODIC_DAMAGE",
			"RANGE_DAMAGE",
			"SWING_DAMAGE"
		};

		private static Client _client;
		private static Func<string> _tacticVersion;
		private static DateTime _lastDamageLogUtc = DateTime.MinValue;
		private const int DamageLogMinIntervalMs = 75;

		public static void TryRegister(Client client, Func<string> getTacticVersion)
		{
			if (!CombatEventsJsonl.IsReady || client?.LuaEventListener == null)
			{
				return;
			}

			_client = client;
			_tacticVersion = getTacticVersion ?? (() => string.Empty);
			foreach (var key in DamageSubeventKeys)
			{
				client.LuaEventListener.TryBind(key, OnCleuDamage);
			}
		}

		private static void OnCleuDamage(LuaEventArgs e)
		{
			try
			{
				if (!CombatEventsJsonl.IsReady || _client?.Player == null || e?.Args == null || e.Args.Count < 12)
				{
					return;
				}

				var now = DateTime.UtcNow;
				if (_lastDamageLogUtc != DateTime.MinValue
					&& (now - _lastDamageLogUtc).TotalMilliseconds < DamageLogMinIntervalMs)
				{
					return;
				}

				if (!TryParseCleuDamage(e.Args, out var subEvent, out var srcGuid, out var dstGuid, out var spellId, out var amount))
				{
					return;
				}

				long playerGuid = _client.Player.GUID;
				string eventKind;
				long otherGuid;
				if (dstGuid == playerGuid && srcGuid != playerGuid)
				{
					eventKind = "damage_in";
					otherGuid = srcGuid;
				}
				else if (srcGuid == playerGuid && dstGuid != playerGuid)
				{
					eventKind = "damage_out";
					otherGuid = dstGuid;
				}
				else
				{
					return;
				}

				GameObject other = _client.ObjectManager?.FirstOrDefault(o => o != null && o.GUID == otherGuid);
				float dist = other != null ? _client.Player.GetDistance(other) : 0f;
				string tactic = _tacticVersion != null ? _tacticVersion() : string.Empty;
				string reason = "cleu_" + (subEvent ?? "unknown").ToLowerInvariant();
				_lastDamageLogUtc = now;
				CombatEventsJsonl.Log(eventKind, _client, other, dist, tactic, o =>
				{
					o["reason"] = reason;
					o["cleuSubEvent"] = subEvent ?? string.Empty;
					o["spellId"] = spellId;
					o["amount"] = amount;
					o["sourceGuid"] = srcGuid;
					o["destGuid"] = dstGuid;
				});
			}
			catch
			{
			}
		}

		/// <summary>WoW 3.3.x CLEU: Args[0]=timestamp, [1]=subEvent, [2]=hideCaster, [3]=srcGUID, …</summary>
		private static bool TryParseCleuDamage(
			System.Collections.Generic.IList<string> a,
			out string subEvent,
			out long srcGuid,
			out long dstGuid,
			out int spellId,
			out int amount)
		{
			subEvent = null;
			srcGuid = 0;
			dstGuid = 0;
			spellId = 0;
			amount = 0;
			if (a == null || a.Count < 12)
			{
				return false;
			}

			subEvent = a[1];
			if (!TryParseWowGuidHex(a[3], out srcGuid) || !TryParseWowGuidHex(a[7], out dstGuid))
			{
				return false;
			}

			if (string.Equals(subEvent, "SWING_DAMAGE", StringComparison.OrdinalIgnoreCase))
			{
				if (a.Count < 12)
				{
					return false;
				}

				return int.TryParse(a[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) && amount > 0;
			}

			if (a.Count < 15)
			{
				return false;
			}

			int.TryParse(a[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out spellId);
			return int.TryParse(a[14], NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) && amount > 0;
		}

		private static bool TryParseWowGuidHex(string s, out long guid)
		{
			guid = 0;
			if (string.IsNullOrWhiteSpace(s))
			{
				return false;
			}

			try
			{
				var t = s.Trim();
				if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
				{
					t = t.Substring(2);
				}

				guid = Convert.ToInt64(t, 16);
				return guid != 0;
			}
			catch
			{
				return false;
			}
		}
	}
}
