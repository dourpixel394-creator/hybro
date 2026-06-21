using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Lightweight runtime loader for tactics files.
	/// Tracks tactics.version.json and reloads tactics.json without process restart.
	/// Invalid snapshots are rejected (previous tactics kept); numeric fields are clamped to contract ranges.
	/// </summary>
	internal sealed class RuntimeTacticsStore
	{
		private sealed class MobNameRuleEntry
		{
			public string NameContains;
			public JObject Rule;
		}

		private const float MinEngageYards = 1f;
		private const float MaxEngageYards = 80f;
		private const float MinDisengageYards = 1f;
		private const float MaxDisengageYards = 100f;
		private const int MaxRotationItems = 32;
		private const int MaxRotationLabelLength = 64;
		private const int MaxByMobEntryKeys = 800;
		private const int MaxByMobNameRules = 64;
		private const int MaxTacticsVersionLabelLength = 96;

		private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(900);
		private DateTime _lastRefreshUtc = DateTime.MinValue;

		private readonly string _versionPath;
		private readonly string _tacticsPath;
		private readonly Action<string> _log;

		private string _loadedVersion;
		/// <summary>Last tacticsVersion from tactics.version.json that failed validation (avoid hot-loop on bad publish).</summary>
		private string _rejectedVersion;

		private DateTime _rejectedTacticsFileWriteUtc = DateTime.MinValue;

		private int? _panicHpPct;
		private string _tacticsJsonVersion = string.Empty;
		private float? _defaultEngage;
		private float? _defaultDisengage;
		private string _dotPolicy = string.Empty;
		private readonly List<string> _rotationLabels = new List<string>();
		private int? _maxHostilesBeforeRetreat;
		private readonly Dictionary<int, JObject> _byMobEntry = new Dictionary<int, JObject>();
		private readonly List<MobNameRuleEntry> _byMobNameContains = new List<MobNameRuleEntry>();

		public RuntimeTacticsStore(string baseDirectory, Action<string> log)
		{
			_log = log ?? (_ => { });
			var root = ResolveRepoRoot(baseDirectory);
			var tacticsDir = Path.Combine(root, "runtime", "tactics");
			_versionPath = Path.Combine(tacticsDir, "tactics.version.json");
			_tacticsPath = Path.Combine(tacticsDir, "tactics.json");
		}

		public int GetLowResourceThresholdOrDefault(int fallback)
		{
			if (_panicHpPct.HasValue && _panicHpPct.Value >= 1 && _panicHpPct.Value <= 100)
			{
				return _panicHpPct.Value;
			}

			return fallback;
		}

		public int GetMaxHostilesBeforeRetreatOrDefault(int fallback)
		{
			if (_maxHostilesBeforeRetreat.HasValue
				&& _maxHostilesBeforeRetreat.Value >= 1
				&& _maxHostilesBeforeRetreat.Value <= 20)
			{
				return _maxHostilesBeforeRetreat.Value;
			}

			return fallback;
		}

		public string GetActiveTacticsVersionLabel()
		{
			if (!string.IsNullOrEmpty(_tacticsJsonVersion))
			{
				return _tacticsJsonVersion;
			}

			return _loadedVersion ?? string.Empty;
		}

		public string GetDotPolicyOrDefault(string fallback)
		{
			return NormalizeDotPolicy(string.IsNullOrEmpty(_dotPolicy) ? fallback : _dotPolicy);
		}

		public IReadOnlyList<string> GetRotationLabelsOrEmpty()
		{
			return _rotationLabels;
		}

		/// <summary>defaults.rotation + optional override из правила моба.</summary>
		public IReadOnlyList<string> GetEffectiveRotation(GameObject target)
		{
			var rule = ResolveMobRule(target);
			if (rule != null && rule["rotation"] is JArray arr && arr.Count > 0)
			{
				var list = SanitizeRotationArray(arr);
				if (list.Count > 0)
				{
					return list;
				}
			}

			return _rotationLabels;
		}

		/// <summary>defaults.dotPolicy + optional override из правила моба.</summary>
		public string GetEffectiveDotPolicy(string fallback, GameObject target)
		{
			var rule = ResolveMobRule(target);
			var fromMob = rule?["dotPolicy"]?.Value<string>();
			if (!string.IsNullOrWhiteSpace(fromMob))
			{
				return NormalizeDotPolicy(fromMob.Trim());
			}

			return GetDotPolicyOrDefault(fallback);
		}

		public static string NormalizeDotPolicy(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return "safe";
			}

			var v = value.Trim().ToLowerInvariant();
			if (v == "none" || v == "safe" || v == "aggressive")
			{
				return v;
			}

			return "safe";
		}

		/// <summary>
		/// Resolves engage/disengage for ranged profile (defaults + mob rule preferredDistance).
		/// </summary>
		public void GetRangedDistances(float mlEngage, float mlDisengage, GameObject target, out float engage, out float disengage)
		{
			engage = ClampEngage(_defaultEngage ?? mlEngage);
			disengage = ClampDisengage(_defaultDisengage ?? mlDisengage);

			var rule = ResolveMobRule(target);
			if (rule != null)
			{
				var prefToken = rule["preferredDistance"];
				if (prefToken != null && prefToken.Type != JTokenType.Null)
				{
					if (float.TryParse(prefToken.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pref))
					{
						engage = ClampEngage(pref);
					}
				}

				var disTok = rule["disengageDistance"];
				if (disTok != null && disTok.Type != JTokenType.Null)
				{
					if (float.TryParse(disTok.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dMob))
					{
						disengage = ClampDisengage(dMob);
					}
				}
			}

			engage = ClampEngage(engage);
			disengage = ClampDisengage(disengage);

			if (disengage <= engage + 2f)
			{
				disengage = ClampDisengage(engage + Math.Max(3f, mlDisengage - mlEngage));
			}

			disengage = ClampDisengage(disengage);
			engage = ClampEngage(engage);
		}

		public void RefreshIfDue()
		{
			var now = DateTime.UtcNow;
			if (_lastRefreshUtc != DateTime.MinValue && now - _lastRefreshUtc < RefreshInterval)
			{
				return;
			}

			_lastRefreshUtc = now;
			TryRefresh();
		}

		private void TryRefresh()
		{
			try
			{
				if (!File.Exists(_versionPath) || !File.Exists(_tacticsPath))
				{
					return;
				}

				var versionObj = JObject.Parse(File.ReadAllText(_versionPath));
				var version = (string)versionObj["tacticsVersion"];
				if (string.IsNullOrWhiteSpace(version) || string.Equals(version, _loadedVersion, StringComparison.Ordinal))
				{
					return;
				}

				var tacticsWriteUtc = File.GetLastWriteTimeUtc(_tacticsPath);
				if (string.Equals(version, _rejectedVersion, StringComparison.Ordinal))
				{
					if (tacticsWriteUtc == _rejectedTacticsFileWriteUtc)
					{
						return;
					}

					_rejectedVersion = null;
				}

				var tacticsText = File.ReadAllText(_tacticsPath);
				if (string.IsNullOrWhiteSpace(tacticsText) || tacticsText.Length > 2_000_000)
				{
					_rejectedVersion = version;
					_log($"tactics reload rejected: tactics.json empty or too large (versionFile={version})");
					return;
				}

				var tacticsObj = JObject.Parse(tacticsText);
				if (!TryBuildValidatedSnapshot(tacticsObj, version, out var snap, out var rejectReason))
				{
					_rejectedVersion = version;
					_rejectedTacticsFileWriteUtc = tacticsWriteUtc;
					_log($"tactics reload rejected: {rejectReason} (versionFile={version})");
					return;
				}

				_loadedVersion = version;
				_rejectedVersion = null;
				_rejectedTacticsFileWriteUtc = DateTime.MinValue;
				_panicHpPct = snap.PanicHpPct;
				_maxHostilesBeforeRetreat = snap.MaxHostilesBeforeRetreat;
				_defaultEngage = snap.DefaultEngage;
				_defaultDisengage = snap.DefaultDisengage;
				_dotPolicy = snap.DotPolicy ?? string.Empty;
				_tacticsJsonVersion = snap.TacticsJsonVersion ?? string.Empty;

				_rotationLabels.Clear();
				_rotationLabels.AddRange(snap.Rotation);

				_byMobEntry.Clear();
				foreach (var kv in snap.ByMobEntry)
				{
					_byMobEntry[kv.Key] = kv.Value;
				}

				_byMobNameContains.Clear();
				_byMobNameContains.AddRange(snap.ByMobNameContains);

				_log(
					$"tactics reload: versionFile={_loadedVersion}, tacticsJsonVersion={_tacticsJsonVersion}, panicHpPct={(_panicHpPct?.ToString() ?? "n/a")}, engage={(_defaultEngage?.ToString() ?? "cfg")}, disengage={(_defaultDisengage?.ToString() ?? "cfg")}, maxHostiles={(_maxHostilesBeforeRetreat?.ToString() ?? "cfg")}, rotationItems={_rotationLabels.Count}, mobRules={_byMobEntry.Count}");
			}
			catch (Exception ex)
			{
				_log($"tactics reload error: {ex.Message}");
			}
		}

		private sealed class TacticsSnapshot
		{
			public int? PanicHpPct;
			public int? MaxHostilesBeforeRetreat;
			public float? DefaultEngage;
			public float? DefaultDisengage;
			public string DotPolicy;
			public string TacticsJsonVersion;
			public List<string> Rotation = new List<string>();
			public Dictionary<int, JObject> ByMobEntry = new Dictionary<int, JObject>();
			public List<MobNameRuleEntry> ByMobNameContains = new List<MobNameRuleEntry>();
		}

		private bool TryBuildValidatedSnapshot(JObject tacticsObj, string versionFileVersion, out TacticsSnapshot snap, out string rejectReason)
		{
			snap = new TacticsSnapshot();
			rejectReason = null;
			if (tacticsObj == null)
			{
				rejectReason = "root is null";
				return false;
			}

			var defaults = tacticsObj["defaults"] as JObject;
			if (defaults == null)
			{
				rejectReason = "missing defaults";
				return false;
			}

			var rotArr = defaults["rotation"] as JArray;
			if (rotArr == null || rotArr.Count == 0)
			{
				rejectReason = "defaults.rotation missing or empty";
				return false;
			}

			snap.Rotation = SanitizeRotationArray(rotArr);
			if (snap.Rotation.Count == 0)
			{
				rejectReason = "defaults.rotation has no usable labels after sanitize";
				return false;
			}

			var eTok = defaults["engageDistance"];
			if (eTok == null || !TryParseEngage(eTok, out snap.DefaultEngage))
			{
				rejectReason = "defaults.engageDistance missing or out of range";
				return false;
			}

			var dTok = defaults["disengageDistance"];
			if (dTok == null || !TryParseDisengage(dTok, out snap.DefaultDisengage))
			{
				rejectReason = "defaults.disengageDistance missing or out of range";
				return false;
			}

			snap.DefaultEngage = ClampEngage(snap.DefaultEngage.Value);
			snap.DefaultDisengage = ClampDisengage(snap.DefaultDisengage.Value);
			if (snap.DefaultDisengage <= snap.DefaultEngage + 2f)
			{
				rejectReason = "defaults.disengageDistance must be > engageDistance + 2";
				return false;
			}

			snap.DotPolicy = NormalizeDotPolicy((string)defaults["dotPolicy"] ?? string.Empty);

			var panicToken = tacticsObj.SelectToken("safety.panicHpPct");
			if (panicToken == null || panicToken.Type == JTokenType.Null
				|| !int.TryParse(panicToken.ToString(), out var panicRaw))
			{
				rejectReason = "safety.panicHpPct missing or not an integer";
				return false;
			}

			if (panicRaw < 1 || panicRaw > 100)
			{
				rejectReason = "safety.panicHpPct out of range 1..100";
				return false;
			}

			snap.PanicHpPct = panicRaw;

			var maxHostToken = tacticsObj.SelectToken("safety.maxHostilesBeforeRetreat");
			if (maxHostToken == null || maxHostToken.Type == JTokenType.Null
				|| !int.TryParse(maxHostToken.ToString(), out var mhRaw))
			{
				rejectReason = "safety.maxHostilesBeforeRetreat missing or not an integer";
				return false;
			}

			if (mhRaw < 1 || mhRaw > 20)
			{
				rejectReason = "safety.maxHostilesBeforeRetreat out of range 1..20";
				return false;
			}

			snap.MaxHostilesBeforeRetreat = mhRaw;

			var ver = (string)tacticsObj["version"];
			if (string.IsNullOrWhiteSpace(ver))
			{
				snap.TacticsJsonVersion = SanitizeVersionLabel(versionFileVersion);
			}
			else
			{
				snap.TacticsJsonVersion = SanitizeVersionLabel(ver);
			}

			var byEntry = tacticsObj["byMobEntry"] as JObject;
			if (byEntry != null)
			{
				if (byEntry.Count > MaxByMobEntryKeys)
				{
					rejectReason = $"byMobEntry has too many keys (>{MaxByMobEntryKeys})";
					return false;
				}

				foreach (var prop in byEntry.Properties())
				{
					if (!int.TryParse(prop.Name, out var entryId) || !(prop.Value is JObject jo))
					{
						continue;
					}

					snap.ByMobEntry[entryId] = jo;
				}
			}

			if (tacticsObj["byMobNameContains"] is JArray nameArr)
			{
				if (nameArr.Count > MaxByMobNameRules)
				{
					rejectReason = $"byMobNameContains too many entries (>{MaxByMobNameRules})";
					return false;
				}

				foreach (var item in nameArr)
				{
					if (!(item is JObject o))
					{
						continue;
					}

					var nc = (string)o["nameContains"];
					if (!(o["rule"] is JObject rule) || string.IsNullOrWhiteSpace(nc) || nc.Length < 2)
					{
						continue;
					}

					if (nc.Length > 128)
					{
						rejectReason = "byMobNameContains.nameContains too long";
						return false;
					}

					snap.ByMobNameContains.Add(new MobNameRuleEntry { NameContains = nc.Trim(), Rule = rule });
				}
			}

			return true;
		}

		private static string SanitizeVersionLabel(string v)
		{
			if (string.IsNullOrWhiteSpace(v))
			{
				return "unknown";
			}

			var t = v.Trim();
			return t.Length > MaxTacticsVersionLabelLength ? t.Substring(0, MaxTacticsVersionLabelLength) : t;
		}

		private static bool TryParseEngage(JToken tok, out float? v)
		{
			v = null;
			if (tok == null || tok.Type == JTokenType.Null)
			{
				return false;
			}

			if (!float.TryParse(tok.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
			{
				return false;
			}

			if (f < MinEngageYards || f > MaxEngageYards || float.IsNaN(f) || float.IsInfinity(f))
			{
				return false;
			}

			v = f;
			return true;
		}

		private static bool TryParseDisengage(JToken tok, out float? v)
		{
			v = null;
			if (tok == null || tok.Type == JTokenType.Null)
			{
				return false;
			}

			if (!float.TryParse(tok.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
			{
				return false;
			}

			if (f < MinDisengageYards || f > MaxDisengageYards || float.IsNaN(f) || float.IsInfinity(f))
			{
				return false;
			}

			v = f;
			return true;
		}

		private static float ClampEngage(float yards)
		{
			if (float.IsNaN(yards) || float.IsInfinity(yards))
			{
				return MinEngageYards;
			}

			if (yards < MinEngageYards)
			{
				return MinEngageYards;
			}

			if (yards > MaxEngageYards)
			{
				return MaxEngageYards;
			}

			return yards;
		}

		private static float ClampDisengage(float yards)
		{
			if (float.IsNaN(yards) || float.IsInfinity(yards))
			{
				return MinDisengageYards;
			}

			if (yards < MinDisengageYards)
			{
				return MinDisengageYards;
			}

			if (yards > MaxDisengageYards)
			{
				return MaxDisengageYards;
			}

			return yards;
		}

		private static List<string> SanitizeRotationArray(JArray rotArr)
		{
			var list = new List<string>();
			if (rotArr == null)
			{
				return list;
			}

			foreach (var x in rotArr)
			{
				if (list.Count >= MaxRotationItems)
				{
					break;
				}

				var s = x?.Value<string>();
				if (string.IsNullOrWhiteSpace(s))
				{
					continue;
				}

				var t = s.Trim();
				if (t.Length > MaxRotationLabelLength)
				{
					t = t.Substring(0, MaxRotationLabelLength);
				}

				list.Add(t);
			}

			return list;
		}

		private JObject ResolveMobRule(GameObject target)
		{
			if (target == null)
			{
				return null;
			}

			int entry = (int)target.EntryID;
			if (_byMobEntry.TryGetValue(entry, out var byId))
			{
				return byId;
			}

			string name = target.WorldObjectName ?? string.Empty;
			foreach (var nameRule in _byMobNameContains)
			{
				if (name.IndexOf(nameRule.NameContains, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return nameRule.Rule;
				}
			}

			return null;
		}

		private static string ResolveRepoRoot(string baseDirectory)
		{
			string[] candidates =
			{
				baseDirectory ?? string.Empty,
				Path.Combine(baseDirectory ?? string.Empty, "..", "..", "..", ".."),
				Environment.CurrentDirectory
			};

			foreach (var c in candidates)
			{
				if (string.IsNullOrWhiteSpace(c))
				{
					continue;
				}

				var full = Path.GetFullPath(c);
				var runtimeTactics = Path.Combine(full, "runtime", "tactics");
				if (Directory.Exists(runtimeTactics))
				{
					return full;
				}
			}

			return Path.GetFullPath(baseDirectory ?? Environment.CurrentDirectory);
		}
	}
}
