using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpellFire.Primer;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Вся ML-логика варлока: per-entry статистика, combat learning mode, contextual bandit, датасет/модель на диске, метрики боя для награды.
	/// </summary>
	internal sealed partial class WarlockLearningService
	{
		private const int BanditMaxStepsPerEpisode = 120;

		private readonly WarlockCombatLearningConfig _ml;
		private readonly Action<string> _safeDebugLog;
		private readonly Action _onFightMetricsFinalizedClearUi;
		private readonly Action _onAfterNewFightStarted;
		private readonly string _combatDatasetPath;
		private readonly string _combatModelPath;
		private readonly string _combatBanditPath;

		private readonly CombatContextualBandit _contextualBandit = new CombatContextualBandit();
		private readonly List<CombatContextualBandit.LearningStep> _banditEpisodeSteps = new List<CombatContextualBandit.LearningStep>();
		private int _learningTelemetryBanditEpisodes;
		private readonly Queue<bool> _recentCombatOutcomes = new Queue<bool>();
		private readonly Dictionary<int, NearestTargetInteractWork.TargetLearningStats> _targetLearningByEntry =
			new Dictionary<int, NearestTargetInteractWork.TargetLearningStats>();

		private NearestTargetInteractWork.CombatLearningMode _combatLearningMode = NearestTargetInteractWork.CombatLearningMode.Normal;

		private long _activeFightTargetGuid;
		private int _activeFightTargetEntry;
		private DateTime _activeFightStartedAt = DateTime.MinValue;
		private int _activeFightStartHp = -1;

		private bool _banditLastFightEndedWithNoCastAvailable;
		private double _banditFightMeleeSeconds;
		private double _banditFightEmergencySeconds;
		private DateTime _banditLastFightTimingUpdateAt = DateTime.MinValue;
		private int _banditFightStartManaPct = -1;
		private int _banditFightMaxHostiles;
		private bool _banditFightUsedPanic;

		private Func<int, bool> _isHopelessTargetByLearning;
		private Func<GameObject, bool> _isBanditDangerousEnemyCast;

		public WarlockLearningService(
			WarlockCombatLearningConfig ml,
			string combatDatasetPath,
			string combatModelPath,
			string combatBanditPath,
			Action<string> safeDebugLog,
			Action onFightMetricsFinalizedClearUi,
			Action onAfterNewFightStarted)
		{
			_ml = ml ?? throw new ArgumentNullException(nameof(ml));
			_combatDatasetPath = combatDatasetPath ?? throw new ArgumentNullException(nameof(combatDatasetPath));
			_combatModelPath = combatModelPath ?? throw new ArgumentNullException(nameof(combatModelPath));
			_combatBanditPath = combatBanditPath ?? throw new ArgumentNullException(nameof(combatBanditPath));
			_safeDebugLog = safeDebugLog ?? throw new ArgumentNullException(nameof(safeDebugLog));
			_onFightMetricsFinalizedClearUi = onFightMetricsFinalizedClearUi ?? throw new ArgumentNullException(nameof(onFightMetricsFinalizedClearUi));
			_onAfterNewFightStarted = onAfterNewFightStarted ?? throw new ArgumentNullException(nameof(onAfterNewFightStarted));
		}

		internal void AttachTargeting(Func<int, bool> isHopelessTargetByLearning, Func<GameObject, bool> isBanditDangerousEnemyCast)
		{
			_isHopelessTargetByLearning = isHopelessTargetByLearning ?? throw new ArgumentNullException(nameof(isHopelessTargetByLearning));
			_isBanditDangerousEnemyCast = isBanditDangerousEnemyCast ?? throw new ArgumentNullException(nameof(isBanditDangerousEnemyCast));
		}

		internal Dictionary<int, NearestTargetInteractWork.TargetLearningStats> TargetLearningByEntry => _targetLearningByEntry;

		internal NearestTargetInteractWork.CombatLearningMode CombatLearningMode => _combatLearningMode;

		internal long ActiveFightTargetGuid => _activeFightTargetGuid;

		internal int ActiveFightTargetEntry => _activeFightTargetEntry;

		internal DateTime ActiveFightStartedAt => _activeFightStartedAt;

		internal double BanditFightMeleeSeconds => _banditFightMeleeSeconds;

		internal double BanditFightEmergencySeconds => _banditFightEmergencySeconds;

		internal void MarkBanditFightUsedPanic()
		{
			_banditFightUsedPanic = true;
		}

		internal void InitializeOnStartup()
		{
			LoadCombatModel();
			_contextualBandit.Load(_combatBanditPath);
		}

		internal int CountTableContexts() => _contextualBandit.CountTableContexts();

		internal int CountLinearActions() => _contextualBandit.CountLinearActions();

		internal int RecentCombatOutcomesQueueSize => _recentCombatOutcomes.Count;

		internal void TryCompleteBanditLearningEpisode(bool success, double? precomputedBanditR, Client client)
		{
			if (_banditEpisodeSteps.Count == 0)
			{
				return;
			}

			int distinctCtx = _banditEpisodeSteps.Select(s => s.ContextKey).Distinct().Count();
			int stepN = _banditEpisodeSteps.Count;
			double ttkSec = _activeFightStartedAt == DateTime.MinValue
				? 0
				: (DateTime.UtcNow - _activeFightStartedAt).TotalSeconds;
			double r = precomputedBanditR ?? ComputeCompositeBanditReward(success, client);
			if (double.IsNaN(r) || double.IsInfinity(r))
			{
				LearningTelemetry.LogAnomaly("bad_bandit_reward", $"value={r}");
				_banditEpisodeSteps.Clear();
				return;
			}

			_contextualBandit.CompleteEpisode(r, _banditEpisodeSteps, _ml.DeduplicateBanditStepsPerEpisode);
			_contextualBandit.Save(_combatBanditPath);
			_safeDebugLog($"bandit episode: r={r:F2} success={(success ? 1 : 0)} steps={stepN} tableCtx={_contextualBandit.CountTableContexts()}");
			_learningTelemetryBanditEpisodes++;
			LearningTelemetry.Log("bandit_episode", o =>
			{
				o["r"] = Math.Round(r, 4);
				o["success"] = success;
				o["steps"] = stepN;
				o["distinctContexts"] = distinctCtx;
				o["ttkSec"] = Math.Round(ttkSec, 2);
				o["peakHostiles"] = _banditFightMaxHostiles;
				o["panic"] = _banditFightUsedPanic;
				o["tableContextsAfter"] = _contextualBandit.CountTableContexts();
				o["linearActionsCount"] = _contextualBandit.CountLinearActions();
			});
			if (stepN > 0 && ttkSec < 0.2 && r > 0.9)
			{
				LearningTelemetry.LogAnomaly("suspicious_short_fight", $"ttk={ttkSec:F2}s steps={stepN} r={r:F2}");
			}

			if (_learningTelemetryBanditEpisodes > 0 && _learningTelemetryBanditEpisodes % 20 == 0)
			{
				LogLearningPeriodicSnapshot();
			}

			_banditEpisodeSteps.Clear();
		}

		private void LogLearningPeriodicSnapshot()
		{
			int kills = _recentCombatOutcomes.Count(x => x);
			int deaths = _recentCombatOutcomes.Count(x => !x);
			LearningTelemetry.Log("periodic_snapshot", o =>
			{
				o["banditEpisodesThisSession"] = _learningTelemetryBanditEpisodes;
				o["combatLearningMode"] = _combatLearningMode.ToString().ToLowerInvariant();
				o["recentKills50"] = kills;
				o["recentDeaths50"] = deaths;
				o["recentOutcomesN"] = _recentCombatOutcomes.Count;
				o["targetTypesTracked"] = _targetLearningByEntry.Count;
				o["banditTableContexts"] = _contextualBandit.CountTableContexts();
			});
		}

		private double ComputeCompositeBanditReward(bool success, Client client)
		{
			var p = client?.Player;
			double ttk = _activeFightStartedAt == DateTime.MinValue
				? 1.0
				: Math.Max(0.1, (DateTime.UtcNow - _activeFightStartedAt).TotalSeconds);
			int sh = _activeFightStartHp >= 0 ? _activeFightStartHp : (p?.HealthPct ?? 0);
			int sm = _banditFightStartManaPct >= 0 ? _banditFightStartManaPct : (p?.ManaPct ?? 0);
			int eh = p?.HealthPct ?? 0;
			int em = p?.ManaPct ?? 0;
			double r = success ? 1.0 : -0.72;
			if (success)
			{
				double tFast = _ml.BanditRewardTtkFastSec;
				double tGood = _ml.BanditRewardTtkGoodSec;
				double tSlow = _ml.BanditRewardTtkSlowSec;
				double tVery = _ml.BanditRewardTtkVerySlowSec;
				if (ttk < tFast) r += 0.1;
				else if (ttk < tGood) r += 0.14;
				else if (ttk > tVery) r -= 0.12;
				else if (ttk > tSlow) r -= 0.06;
				int hpL = Math.Max(0, sh - eh);
				r += 0.0012 * Math.Max(0, 50 - Math.Min(90, hpL * 2));
				if (hpL > 50) r -= 0.1;
				if (p != null && p.MaxMana > 0)
				{
					int mL = Math.Max(0, sm - em);
					r += 0.0006 * Math.Max(0, 25 - Math.Min(60, mL));
					if (em < 8) r -= 0.05;
				}
			}

			if (_banditFightMaxHostiles > 2)
			{
				r -= 0.055 * (_banditFightMaxHostiles - 2);
			}

			if (_banditFightUsedPanic)
			{
				r += success ? 0.12 : 0.06;
			}

			if (success)
			{
				double incDps = 0;
				if (_activeFightStartHp >= 0 && p != null)
				{
					int hpL = Math.Max(0, _activeFightStartHp - p.HealthPct);
					incDps = hpL / Math.Max(0.1, ttk);
				}

				if (ttk > 0.5
					&& ttk <= _ml.BanditFastKillTtkMaxSec
					&& incDps >= 0
					&& incDps <= _ml.BanditFastKillLowIncomingDpsMax)
				{
					r += _ml.BanditFastKillSuccessBonus;
				}

				if (ttk > _ml.BanditStallSingleTargetTtkSec
					&& _banditFightMaxHostiles <= _ml.BanditPeakHostilesForStallCheck)
				{
					r -= _ml.BanditStallSuccessPenalty;
				}
			}

			if (!success && _banditLastFightEndedWithNoCastAvailable)
			{
				r -= 0.12;
			}

			if (_banditFightEmergencySeconds > 0.5 && _banditFightMeleeSeconds > 0.5)
			{
				double t = Math.Min(1.0, Math.Min(_banditFightEmergencySeconds, _banditFightMeleeSeconds) / 8.0);
				r -= 0.1 * t;
			}

			int entry = _activeFightTargetEntry > 0 ? _activeFightTargetEntry : 0;
			if (entry > 0 && _isHopelessTargetByLearning != null && _isHopelessTargetByLearning(entry))
			{
				r -= success ? 0.02 : 0.14;
			}

			if (success && _banditFightEmergencySeconds >= 2.0 && p != null && _activeFightStartHp > 0)
			{
				bool hpStabilized = p.HealthPct >= Math.Max(12, _activeFightStartHp - 25);
				bool meleePressureDropped = _banditFightMeleeSeconds < _banditFightEmergencySeconds * 0.75;
				if (hpStabilized && meleePressureDropped)
				{
					r += 0.08;
				}
			}

			return Math.Max(-1.4, Math.Min(1.45, r));
		}

		private static float ClassifyBanditThreatCategory01(int hostilesNow, int peakHostiles)
		{
			int m = Math.Max(hostilesNow, peakHostiles);
			if (m <= 1) return 0f;
			if (m <= 3) return 0.5f;
			return 1f;
		}

		private static int BucketByThresholds(double value, double t1, double t2, double t3)
		{
			if (value <= t1) return 0;
			if (value <= t2) return 1;
			if (value <= t3) return 2;
			return 3;
		}
	}
}
