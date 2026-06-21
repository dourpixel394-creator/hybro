using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpellFire.Primer;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Contract log <c>logs/combat/combat_events.jsonl</c> (self-learning bot).
	/// </summary>
	internal static class CombatEventsJsonl
	{
		private static readonly object Sync = new object();
		private static string _path;
		private static bool _ready;

		public static bool IsReady => _ready;
		public static string LastInitError { get; private set; }

		public static void Init(string baseDirectory)
		{
			LastInitError = null;
			try
			{
				string root = Path.GetFullPath(Path.Combine(baseDirectory ?? string.Empty, "logs", "combat"));
				Directory.CreateDirectory(root);
				_path = Path.GetFullPath(Path.Combine(root, "combat_events.jsonl"));
				_ready = true;
			}
			catch (Exception ex)
			{
				LastInitError = ex.Message;
				_path = null;
				_ready = false;
			}
		}

		public static void Log(
			string eventKind,
			Client client,
			GameObject target,
			float distanceToTarget,
			string tacticVersion,
			Action<JObject> enrich = null)
		{
			if (!_ready || string.IsNullOrEmpty(_path) || client?.Player == null)
			{
				return;
			}

			try
			{
				var o = new JObject
				{
					["tsUtc"] = FormatTsUtc(),
					["sessionId"] = string.IsNullOrEmpty(LearningTelemetry.SessionId)
						? "nosession"
						: LearningTelemetry.SessionId,
					["event"] = eventKind,
					["player"] = BuildPlayer(client),
					["target"] = BuildTarget(client, target, distanceToTarget),
					["mapId"] = TryReadMapId(client),
					["tacticVersion"] = tacticVersion ?? string.Empty
				};
				enrich?.Invoke(o);
				var line = o.ToString(Formatting.None);
				lock (Sync)
				{
					File.AppendAllText(_path, line + Environment.NewLine);
				}
			}
			catch
			{
			}
		}

		private static string FormatTsUtc()
		{
			return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z";
		}

		private static int TryReadMapId(Client client)
		{
			try
			{
				return client.Memory.ReadInt32(IntPtr.Zero + Offset.MapId);
			}
			catch
			{
				return 0;
			}
		}

		private static JObject BuildPlayer(Client client)
		{
			var p = client.Player;
			return new JObject
			{
				["hpPct"] = p.HealthPct,
				["manaPct"] = p.MaxMana > 0 ? p.ManaPct : 100,
				["inCombat"] = p.IsInCombat(),
				["isMoving"] = p.IsMoving(),
				["class"] = p.UnitClass.ToString()
			};
		}

		private static JToken BuildTarget(Client client, GameObject target, float distanceToTarget)
		{
			if (target == null)
			{
				return JValue.CreateNull();
			}

			float dist = distanceToTarget;
			if (dist <= 0 && client.Player != null)
			{
				try
				{
					dist = client.Player.GetDistance(target);
				}
				catch
				{
					dist = 0;
				}
			}

			return new JObject
			{
				["guid"] = target.GUID,
				["entryId"] = (int)target.EntryID,
				["name"] = target.WorldObjectName ?? string.Empty,
				["distance"] = Math.Round(dist, 2),
				["hpPct"] = target.HealthPct
			};
		}
	}
}
