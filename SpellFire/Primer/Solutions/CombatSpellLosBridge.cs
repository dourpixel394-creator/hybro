using System;
using System.Globalization;
using SpellFire.Primer;
using SpellFire.Well.Lua;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Ловит <c>SPELL_CAST_FAILED</c> из CLEU: геометрический LoS (стена/дерево) не совпадает с <c>UnitIsVisible</c>.
	/// </summary>
	internal static class CombatSpellLosBridge
	{
		private static readonly object Sync = new object();
		private static Client clientRef;
		private static DateTime lastLosUtc = DateTime.MinValue;
		private static long lastSpellTargetGuid;

		internal static void TryRegister(Client client)
		{
			if (client?.LuaEventListener == null)
			{
				return;
			}

			clientRef = client;
			client.LuaEventListener.TryBind("SPELL_CAST_FAILED", OnSpellCastFailed);
		}

		/// <summary>Игрок недавно получил отказ каста из‑за LoS относительно текущей цели (или dest в логе пуст — любая цель в окне).</summary>
		internal static bool WasLineOfSightFailureForTarget(long currentTargetGuid, TimeSpan window)
		{
			lock (Sync)
			{
				if (lastLosUtc == DateTime.MinValue)
				{
					return false;
				}

				if ((DateTime.UtcNow - lastLosUtc) > window)
				{
					return false;
				}

				if (currentTargetGuid == 0)
				{
					return false;
				}

				if (lastSpellTargetGuid == 0)
				{
					return true;
				}

				return lastSpellTargetGuid == currentTargetGuid;
			}
		}

		private static void OnSpellCastFailed(LuaEventArgs e)
		{
			try
			{
				if (clientRef?.Player == null || e?.Args == null || e.Args.Count < 12)
				{
					return;
				}

				if (!string.Equals(e.Args[1], "SPELL_CAST_FAILED", StringComparison.OrdinalIgnoreCase))
				{
					return;
				}

				if (!TryParseWowGuidHex(e.Args[3], out long srcGuid) || srcGuid != clientRef.Player.GUID)
				{
					return;
				}

				long destGuid = 0;
				if (e.Args.Count > 7)
				{
					TryParseWowGuidHex(e.Args[7], out destGuid);
				}

				if (!ArgsContainLineOfSightFailure(e.Args))
				{
					return;
				}

				lock (Sync)
				{
					lastLosUtc = DateTime.UtcNow;
					lastSpellTargetGuid = destGuid;
				}
			}
			catch
			{
			}
		}

		private static bool ArgsContainLineOfSightFailure(System.Collections.Generic.IList<string> a)
		{
			for (int i = 10; i < a.Count; i++)
			{
				if (IsLineOfSightToken(a[i]))
				{
					return true;
				}
			}

			return false;
		}

		private static bool IsLineOfSightToken(string s)
		{
			if (string.IsNullOrWhiteSpace(s))
			{
				return false;
			}

			string t = s.Trim();
			if (t.Length == 1 && char.IsDigit(t[0]))
			{
				return false;
			}

			if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
			{
				return false;
			}

			if (t.IndexOf("SPELL_FAILED_LINE_OF_SIGHT", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}

			if (t.IndexOf("LINE_OF_SIGHT", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}

			if (t.IndexOf("line of sight", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}

			if (t.IndexOf("поля зрения", StringComparison.OrdinalIgnoreCase) >= 0
			    || t.IndexOf("вне поля", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}

			return false;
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
				string t = s.Trim();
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
