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
	internal sealed partial class WarlockLearningService
	{
		private sealed class TargetLearningStatsPersistence
		{
			public int Fights { get; set; }
			public int Kills { get; set; }
			public int Deaths { get; set; }
			public double AvgTtk { get; set; }
			public double AvgIncomingDps { get; set; }
			public int CastAttempts { get; set; }
			public int CastFails { get; set; }
			public double CastFailRate { get; set; }
			public List<bool> RecentOutcomes { get; set; } = new List<bool>();
		}

		private sealed class CombatModelPersistence
		{
			public List<bool> RecentOutcomes { get; set; } = new List<bool>();
			public Dictionary<string, TargetLearningStatsPersistence> TargetStats { get; set; } =
				new Dictionary<string, TargetLearningStatsPersistence>();
		}

		private string BuildWarlockCooldownProbeLua()
		{
			var slots = _ml.OffensiveSlots;
			int n = Math.Max(1, slots.Length);
			string sum = string.Join("+", slots.Select(s => "nc(" + s + ")"));
			return "\n\nlocal function nc(slot)\n" +
				"  local s,d,e=GetActionCooldown(slot);\n" +
				"  if not d or d<0.001 then return 0 end\n" +
				"  if not s then return 0 end\n" +
				"  local t=GetTime()\n" +
				"  local rem=(s+d)-t\n" +
				"  if rem<=0 then return 0 end\n" +
				"  return math.min(1, rem/d)\n" +
				"end\n" +
				"local a=(" + sum + ")/" + n + "\n" +
				"sf_cds=string.format(\"%f,%f,%f\",nc(" + _ml.SlotLifeTap + "),a,nc(" + _ml.SlotFear + "))\n";
		}

		private void TryGetWarlockSlotCooldowns(Client client, out float cdLifeTap, out float cdOffensive, out float cdFear)
		{
			cdLifeTap = 0f;
			cdOffensive = 0f;
			cdFear = 0f;
			if (client == null)
			{
				return;
			}

			try
			{
				string raw = client.ExecLuaAndGetResult(
					BuildWarlockCooldownProbeLua(),
					"sf_cds");
				if (string.IsNullOrEmpty(raw))
				{
					return;
				}

				var parts = raw.Split(',');
				if (parts.Length < 3)
				{
					return;
				}

				if (float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f0))
				{
					cdLifeTap = f0;
				}

				if (float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f1))
				{
					cdOffensive = f1;
				}

				if (float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f2))
				{
					cdFear = f2;
				}
			}
			catch
			{
			}
		}

		private static bool ComputeFearEffectiveness(
			bool fearRecently,
			float distance,
			bool threat,
			Client client,
			int warlockFearCastHpAt,
			float tooCloseDistance)
		{
			if (!fearRecently || client?.Player == null)
			{
				return false;
			}

			bool gainedDistance = distance > tooCloseDistance + 2f;
			bool threatDropped = !threat;
			bool hpStable = warlockFearCastHpAt > 0 && client.Player.HealthPct >= Math.Max(0, warlockFearCastHpAt - 8);
			return (gainedDistance || threatDropped) && hpStable;
		}

		internal void BuildBanditSnapshot(
			Client client,
			GameObject target,
			float distance,
			NearestTargetInteractWork.CombatState combatState,
			int hostiles18,
			Func<GameObject, Client, bool> isLikelyShortTtkTarget,
			DateTime warlockLastFearAt,
			int warlockFearCastHpAt,
			out string contextKey,
			out double[] features)
		{
			var p = client.Player;
			int hpB = Math.Min(3, p.HealthPct / 25);
			int manaB = p.MaxMana > 0 ? Math.Min(3, p.ManaPct / 25) : 0;
			int distB = distance < 10f ? 0 : (distance < 22f ? 1 : 2);
			bool threat = target != null && WarlockTargetingService.IsThreatToPlayer(target, p.GUID);
			bool enc = target != null && (target.CastingSpellId != 0 || target.ChannelSpellId != 0);
			bool st = isLikelyShortTtkTarget != null && isLikelyShortTtkTarget(target, client);
			int tgtHpB = target != null && target.HealthPct > 0 ? Math.Min(3, target.HealthPct / 25) : 0;
			int host = hostiles18;
			int maxPeak = Math.Max(host, _banditFightMaxHostiles);
			int hostB = Math.Min(3, host);
			int peakB = Math.Min(3, maxPeak);
			TryGetWarlockSlotCooldowns(client, out var cd2, out var cdOff, out var cd7);
			int cdStress = CombatContextualBandit.CategorizeCdStress(cdOff, cd7, cd2);
			bool dang = target != null && _isBanditDangerousEnemyCast != null && _isBanditDangerousEnemyCast(target);
			float threatCat = ClassifyBanditThreatCategory01(host, maxPeak);
			_targetLearningByEntry.TryGetValue(target != null ? (int)target.EntryID : 0, out var entryStats);
			int entryLossStreak = WarlockTargetingService.ComputeEntryLossStreak(entryStats);
			double entryKillRate = entryStats != null && entryStats.Fights > 0 ? (double)entryStats.Kills / entryStats.Fights : 0;
			double entryCastFailRate = entryStats?.CastFailRate ?? 0;
			int entryLossStreakBucket = BucketByThresholds(entryLossStreak, 1, 3, 6);
			int entryKillRateBucket = BucketByThresholds(entryKillRate, 0.1, 0.35, 0.65);
			int entryCastFailBucket = BucketByThresholds(entryCastFailRate, 0.2, 0.45, 0.7);
			int meleeTimeBucket = BucketByThresholds(_banditFightMeleeSeconds, 1.5, 4.5, 9.0);
			int emergencyDurationBucket = BucketByThresholds(_banditFightEmergencySeconds, 1.2, 3.5, 7.5);
			bool fearRecently = warlockLastFearAt != DateTime.MinValue && (DateTime.UtcNow - warlockLastFearAt).TotalSeconds <= 7;
			bool fearEffective = ComputeFearEffectiveness(
				fearRecently,
				distance,
				threat,
				client,
				warlockFearCastHpAt,
				(float)_ml.TooCloseDistance);

			contextKey = CombatContextualBandit.BuildContextKey(
				(int)combatState,
				hpB,
				manaB,
				distB,
				threat ? 1 : 0,
				enc ? 1 : 0,
				(int)_combatLearningMode,
				st ? 1 : 0,
				tgtHpB,
				hostB,
				peakB,
				cdStress,
				entryLossStreakBucket,
				entryKillRateBucket,
				entryCastFailBucket,
				meleeTimeBucket,
				emergencyDurationBucket,
				fearRecently ? 1 : 0,
				fearEffective ? 1 : 0);

			features = CombatContextualBandit.BuildFeatureVector(
				p.HealthPct,
				p.MaxMana > 0 ? p.ManaPct : 100f,
				distance,
				threat,
				enc,
				(int)combatState,
				(int)_combatLearningMode,
				st,
				target != null && target.HealthPct > 0 ? target.HealthPct : 0f,
				host,
				(int)NearestTargetInteractWork.CombatState.Emergency,
				maxPeak,
				cd2,
				cdOff,
				cd7,
				dang,
				threatCat,
				(float)Math.Min(1.0, entryLossStreak / 8.0),
				(float)entryKillRate,
				(float)entryCastFailRate,
				(float)Math.Min(1.0, _banditFightMeleeSeconds / 10.0),
				(float)Math.Min(1.0, _banditFightEmergencySeconds / 10.0),
				fearRecently,
				fearEffective);

			LearningTelemetry.Log("bandit_feature_snapshot", o =>
			{
				o["entry"] = target != null ? (int)target.EntryID : 0;
				o["entryLossStreak"] = entryLossStreak;
				o["entryKillRate"] = entryKillRate;
				o["entryCastFailRate"] = entryCastFailRate;
				o["meleeTimeSec"] = _banditFightMeleeSeconds;
				o["emergencySec"] = _banditFightEmergencySeconds;
				o["fearRecently"] = fearRecently ? 1 : 0;
				o["fearEffective"] = fearEffective ? 1 : 0;
			});
		}

		internal void ResetBanditFightStateForTargetLoss()
		{
			_banditEpisodeSteps.Clear();
			_activeFightTargetGuid = 0;
			_activeFightTargetEntry = 0;
			_activeFightStartedAt = DateTime.MinValue;
			_activeFightStartHp = -1;
			_banditFightStartManaPct = -1;
			_banditFightMaxHostiles = 0;
			_banditFightUsedPanic = false;
			_banditLastFightEndedWithNoCastAvailable = false;
			_banditFightMeleeSeconds = 0;
			_banditFightEmergencySeconds = 0;
			_banditLastFightTimingUpdateAt = DateTime.MinValue;
		}

		internal void RecordBanditLearningStep(string actionKey, string contextKey, IReadOnlyList<double> features)
		{
			if (_banditEpisodeSteps.Count >= BanditMaxStepsPerEpisode)
			{
				return;
			}

			if (string.IsNullOrEmpty(actionKey) || features == null || features.Count != CombatContextualBandit.FeatureDim)
			{
				return;
			}

			var copy = new double[CombatContextualBandit.FeatureDim];
			for (int i = 0; i < copy.Length; i++)
			{
				copy[i] = features[i];
			}

			_banditEpisodeSteps.Add(new CombatContextualBandit.LearningStep
			{
				ActionKey = actionKey,
				ContextKey = contextKey,
				Features = copy
			});
		}

		internal void ApplyBanditBonusesToScoredActions(
			IList<NearestTargetInteractWork.ScoredAction> list,
			string contextKey,
			IReadOnlyList<double> features)
		{
			if (list == null || list.Count == 0 || features == null)
			{
				return;
			}

			foreach (var a in list)
			{
				if (a == null || string.IsNullOrEmpty(a.Key))
				{
					continue;
				}

				var b = _contextualBandit.GetActionBonuses(a.Key, contextKey, features);
				a.Score += b.TableBonus + b.LinearBonus;
			}
		}

		internal void RegisterCombatOutcome(
			Client client,
			bool success,
			string outcome,
			int targetEntryId,
			string warlockLastAction,
			string warlockLastActionReason)
		{
			_banditLastFightEndedWithNoCastAvailable =
				!success && string.Equals(warlockLastActionReason, "no_cast_available", StringComparison.OrdinalIgnoreCase);
			double? banditRForDataset = null;
			if (client?.Player != null)
			{
				banditRForDataset = ComputeCompositeBanditReward(success, client);
			}

			TryCompleteBanditLearningEpisode(success, banditRForDataset, client);
			FinalizeActiveFightMetrics(client, success, targetEntryId);
			_recentCombatOutcomes.Enqueue(success);
			while (_recentCombatOutcomes.Count > 50)
			{
				_recentCombatOutcomes.Dequeue();
			}

			if (targetEntryId > 0)
			{
				if (!_targetLearningByEntry.TryGetValue(targetEntryId, out var stats))
				{
					stats = new NearestTargetInteractWork.TargetLearningStats();
					_targetLearningByEntry[targetEntryId] = stats;
				}

				stats.Outcomes.Enqueue(success);
				while (stats.Outcomes.Count > 20)
				{
					stats.Outcomes.Dequeue();
				}
			}

			_combatLearningMode = ResolveLearningModeForTarget(targetEntryId);

			int recentCount = _recentCombatOutcomes.Count;
			int recentDeaths = _recentCombatOutcomes.Count(x => !x);
			int recentKills = _recentCombatOutcomes.Count(x => x);

			_safeDebugLog($"ml outcome: {outcome}, success={(success ? 1 : 0)}, targetEntry={targetEntryId}, mode={_combatLearningMode.ToString().ToLowerInvariant()}, kills={recentKills}, deaths={recentDeaths}, samples={recentCount}");
			LearningTelemetry.Log("combat_outcome", o =>
			{
				o["outcome"] = outcome;
				o["success"] = success;
				o["targetEntry"] = targetEntryId;
				o["mode"] = _combatLearningMode.ToString().ToLowerInvariant();
				o["banditR"] = banditRForDataset.HasValue ? (JToken)new JValue(banditRForDataset.Value) : JValue.CreateNull();
				o["recentKills50"] = recentKills;
				o["recentDeaths50"] = recentDeaths;
				o["recentSamplesN"] = recentCount;
			});
			AppendCombatDataset(client, warlockLastAction, warlockLastActionReason, outcome, targetEntryId, banditRForDataset);
			SaveCombatModel();
		}

		internal void UpdateFightTracking(
			Client client,
			GameObject target,
			NearestTargetInteractWork.CombatState combatState,
			Func<int, int> countHostiles,
			Action<GameObject> logFightPrelude)
		{
			if (target == null || client?.Player == null)
			{
				return;
			}

			if (_activeFightTargetGuid != target.GUID)
			{
				_banditEpisodeSteps.Clear();
				_activeFightTargetGuid = target.GUID;
				_activeFightTargetEntry = (int)target.EntryID;
				_activeFightStartedAt = DateTime.UtcNow;
				_activeFightStartHp = client.Player.HealthPct;
				_banditFightStartManaPct = client.Player.ManaPct;
				_banditFightMaxHostiles = countHostiles(18);
				_banditFightUsedPanic = false;
				_banditLastFightEndedWithNoCastAvailable = false;
				_banditFightMeleeSeconds = 0;
				_banditFightEmergencySeconds = 0;
				_banditLastFightTimingUpdateAt = DateTime.UtcNow;
				_onAfterNewFightStarted();
				logFightPrelude?.Invoke(target);
			}
			else if (client.Player.IsInCombat())
			{
				int h = countHostiles(18);
				if (h > _banditFightMaxHostiles)
				{
					_banditFightMaxHostiles = h;
				}

				var now = DateTime.UtcNow;
				double dt = _banditLastFightTimingUpdateAt == DateTime.MinValue
					? 0
					: Math.Max(0, (now - _banditLastFightTimingUpdateAt).TotalSeconds);
				_banditLastFightTimingUpdateAt = now;
				if (dt > 0)
				{
					float d = client.Player.GetDistance(target);
					if (d < (float)_ml.NoKiteMeleeDistance)
					{
						_banditFightMeleeSeconds += dt;
					}

					if (combatState == NearestTargetInteractWork.CombatState.Emergency)
					{
						_banditFightEmergencySeconds += dt;
					}
				}
			}
		}

		private void FinalizeActiveFightMetrics(Client client, bool success, int fallbackEntry)
		{
			int entryId = _activeFightTargetEntry > 0 ? _activeFightTargetEntry : fallbackEntry;
			if (entryId > 0)
			{
				if (!_targetLearningByEntry.TryGetValue(entryId, out var stats))
				{
					stats = new NearestTargetInteractWork.TargetLearningStats();
					_targetLearningByEntry[entryId] = stats;
				}

				double ttk = _activeFightStartedAt == DateTime.MinValue ? 0 : Math.Max(0.1, (DateTime.UtcNow - _activeFightStartedAt).TotalSeconds);
				double incomingDps = 0;
				if (_activeFightStartHp >= 0 && client?.Player != null)
				{
					int hpLoss = Math.Max(0, _activeFightStartHp - client.Player.HealthPct);
					incomingDps = hpLoss / Math.Max(0.1, ttk);
				}

				stats.Fights++;
				if (success) stats.Kills++; else stats.Deaths++;
				stats.AvgTtk = UpdateAvg(stats.AvgTtk, ttk, stats.Fights);
				stats.AvgIncomingDps = UpdateAvg(stats.AvgIncomingDps, incomingDps, stats.Fights);
				double failRate = stats.CastAttempts > 0 ? (double)stats.CastFails / stats.CastAttempts : 0;
				stats.CastFailRate = failRate;
			}

			_activeFightTargetGuid = 0;
			_activeFightTargetEntry = 0;
			_activeFightStartedAt = DateTime.MinValue;
			_activeFightStartHp = -1;
			_banditFightStartManaPct = -1;
			_banditLastFightEndedWithNoCastAvailable = false;
			_banditFightMeleeSeconds = 0;
			_banditFightEmergencySeconds = 0;
			_banditLastFightTimingUpdateAt = DateTime.MinValue;
			_onFightMetricsFinalizedClearUi();
		}

		private static double UpdateAvg(double currentAvg, double value, int count)
		{
			if (count <= 1)
			{
				return value;
			}

			return currentAvg + (value - currentAvg) / count;
		}

		private void AppendCombatDataset(
			Client client,
			string warlockLastAction,
			string warlockLastActionReason,
			string outcome,
			int targetEntryId,
			double? banditR = null)
		{
			try
			{
				if (client?.Player == null)
				{
					return;
				}

				var dir = Path.GetDirectoryName(_combatDatasetPath);
				if (!Directory.Exists(dir))
				{
					Directory.CreateDirectory(dir);
				}

				string banditJson = banditR.HasValue
					? string.Format(CultureInfo.InvariantCulture, "{0:F4}", banditR.Value)
					: "null";
				string line = "{" +
					$"\"ts\":\"{DateTime.UtcNow:O}\"," +
					$"\"event\":\"{EscapeJson(outcome)}\"," +
					$"\"targetEntry\":{targetEntryId}," +
					$"\"mode\":\"{_combatLearningMode.ToString().ToLowerInvariant()}\"," +
					$"\"banditR\":{banditJson}," +
					$"\"hp\":{client.Player.HealthPct}," +
					$"\"mana\":{client.Player.ManaPct}," +
					$"\"lastAction\":\"{EscapeJson(warlockLastAction)}\"," +
					$"\"why\":\"{EscapeJson(warlockLastActionReason)}\"" +
					"}";
				File.AppendAllText(_combatDatasetPath, line + Environment.NewLine);
			}
			catch
			{
			}
		}

		internal NearestTargetInteractWork.CombatLearningMode ResolveLearningModeForTarget(int targetEntryId)
		{
			var globalMode = EvaluateGlobalMode(_recentCombatOutcomes);
			var targetMode = EvaluateTargetMode(targetEntryId);
			if (globalMode == NearestTargetInteractWork.CombatLearningMode.Safe
				|| targetMode == NearestTargetInteractWork.CombatLearningMode.Safe)
			{
				return NearestTargetInteractWork.CombatLearningMode.Safe;
			}

			if (targetMode == NearestTargetInteractWork.CombatLearningMode.Aggressive
				&& globalMode != NearestTargetInteractWork.CombatLearningMode.Safe)
			{
				return NearestTargetInteractWork.CombatLearningMode.Aggressive;
			}

			return globalMode;
		}

		internal void RefreshCombatLearningModeForTarget(int targetEntryId)
		{
			_combatLearningMode = ResolveLearningModeForTarget(targetEntryId);
		}

		private static NearestTargetInteractWork.CombatLearningMode EvaluateGlobalMode(IEnumerable<bool> outcomes)
		{
			var arr = outcomes.ToArray();
			int count = arr.Length;
			if (count == 0)
			{
				return NearestTargetInteractWork.CombatLearningMode.Normal;
			}

			int deaths = arr.Count(x => !x);
			int kills = arr.Count(x => x);
			double deathRate = (double)deaths / count;
			if (count >= 6 && (deaths >= 3 || deathRate >= 0.35))
			{
				return NearestTargetInteractWork.CombatLearningMode.Safe;
			}

			if (count >= 10 && kills >= 8 && deaths <= 1)
			{
				return NearestTargetInteractWork.CombatLearningMode.Aggressive;
			}

			return NearestTargetInteractWork.CombatLearningMode.Normal;
		}

		private NearestTargetInteractWork.CombatLearningMode EvaluateTargetMode(int targetEntryId)
		{
			if (targetEntryId <= 0 || !_targetLearningByEntry.TryGetValue(targetEntryId, out var stats))
			{
				return NearestTargetInteractWork.CombatLearningMode.Normal;
			}

			var arr = stats.Outcomes.ToArray();
			int count = arr.Length;
			if (count < 4)
			{
				return NearestTargetInteractWork.CombatLearningMode.Normal;
			}

			int deaths = arr.Count(x => !x);
			int kills = arr.Count(x => x);
			if (deaths >= 2 || stats.CastFailRate >= 0.35 || stats.AvgIncomingDps >= 3.5)
			{
				return NearestTargetInteractWork.CombatLearningMode.Safe;
			}

			if (kills >= 4 && deaths == 0 && stats.CastFailRate <= 0.18 && (stats.AvgIncomingDps <= 2.0 || stats.AvgIncomingDps == 0))
			{
				return NearestTargetInteractWork.CombatLearningMode.Aggressive;
			}

			return NearestTargetInteractWork.CombatLearningMode.Normal;
		}

		private static string EscapeJson(string value)
		{
			if (value == null)
			{
				return string.Empty;
			}

			return value
				.Replace("\\", "\\\\")
				.Replace("\"", "\\\"")
				.Replace("\n", "\\n")
				.Replace("\r", "\\r")
				.Replace("\t", "\\t");
		}

		private void LoadCombatModel()
		{
			try
			{
				if (!File.Exists(_combatModelPath))
				{
					return;
				}

				var json = File.ReadAllText(_combatModelPath);
				var model = JsonConvert.DeserializeObject<CombatModelPersistence>(json);
				if (model == null)
				{
					return;
				}

				_recentCombatOutcomes.Clear();
				if (model.RecentOutcomes != null)
				{
					int skipRecent = Math.Max(0, model.RecentOutcomes.Count - 50);
					foreach (var x in model.RecentOutcomes.Skip(skipRecent))
					{
						_recentCombatOutcomes.Enqueue(x);
					}
				}

				_targetLearningByEntry.Clear();
				if (model.TargetStats != null)
				{
					foreach (var pair in model.TargetStats)
					{
						if (!int.TryParse(pair.Key, out var entry))
						{
							continue;
						}

						var persisted = pair.Value ?? new TargetLearningStatsPersistence();
						var stats = new NearestTargetInteractWork.TargetLearningStats
						{
							Fights = persisted.Fights,
							Kills = persisted.Kills,
							Deaths = persisted.Deaths,
							AvgTtk = persisted.AvgTtk,
							AvgIncomingDps = persisted.AvgIncomingDps,
							CastAttempts = persisted.CastAttempts,
							CastFails = persisted.CastFails,
							CastFailRate = persisted.CastFailRate
						};
						if (persisted.RecentOutcomes != null)
						{
							int skipTarget = Math.Max(0, persisted.RecentOutcomes.Count - 20);
							foreach (var x in persisted.RecentOutcomes.Skip(skipTarget))
							{
								stats.Outcomes.Enqueue(x);
							}
						}
						_targetLearningByEntry[entry] = stats;
					}
				}

				_safeDebugLog($"ml model loaded: targets={_targetLearningByEntry.Count}, recent={_recentCombatOutcomes.Count}");
				LearningTelemetry.Log("ml_model_loaded", o =>
				{
					o["targetTypes"] = _targetLearningByEntry.Count;
					o["recentOutcomes"] = _recentCombatOutcomes.Count;
				});
			}
			catch (Exception ex)
			{
				_safeDebugLog($"ml model load error: {ex.Message}");
				LearningTelemetry.LogAnomaly("ml_model_load", ex.Message);
			}
		}

		private void SaveCombatModel()
		{
			try
			{
				var dir = Path.GetDirectoryName(_combatModelPath);
				if (!Directory.Exists(dir))
				{
					Directory.CreateDirectory(dir);
				}

				var model = new CombatModelPersistence
				{
					RecentOutcomes = _recentCombatOutcomes.ToList(),
					TargetStats = _targetLearningByEntry.ToDictionary(
						x => x.Key.ToString(),
						x => new TargetLearningStatsPersistence
						{
							Fights = x.Value.Fights,
							Kills = x.Value.Kills,
							Deaths = x.Value.Deaths,
							AvgTtk = x.Value.AvgTtk,
							AvgIncomingDps = x.Value.AvgIncomingDps,
							CastAttempts = x.Value.CastAttempts,
							CastFails = x.Value.CastFails,
							CastFailRate = x.Value.CastFailRate,
							RecentOutcomes = x.Value.Outcomes.ToList()
						})
				};

				File.WriteAllText(_combatModelPath, JsonConvert.SerializeObject(model, Formatting.Indented));
				LearningTelemetry.Log("ml_model_saved", o =>
				{
					o["path"] = "combat_model.json";
					o["targetTypes"] = _targetLearningByEntry.Count;
					o["recentOutcomesN"] = _recentCombatOutcomes.Count;
				});
			}
			catch (Exception ex)
			{
				_safeDebugLog($"ml model save error: {ex.Message}");
				LearningTelemetry.LogAnomaly("ml_model_save", ex.Message);
			}
		}

		internal bool IsLikelyShortTtkTarget(GameObject target, Client client)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			bool lowTargetHp = target.HealthPct > 0 && target.HealthPct <= _ml.ShortTtkLowTargetHp;
			bool veryLowTargetHp = target.HealthPct > 0 && target.HealthPct <= _ml.ShortTtkVeryLowTargetHp;
			bool lowManaNow = client.Player.ManaPct >= 0 && client.Player.ManaPct < _ml.ShortTtkLowManaThreshold;
			if (_targetLearningByEntry.TryGetValue((int)target.EntryID, out var stats) && stats.AvgTtk > 0)
			{
				return stats.AvgTtk <= _ml.TtkShortSec || veryLowTargetHp || (lowTargetHp && !lowManaNow);
			}
			return veryLowTargetHp || (lowTargetHp && !lowManaNow);
		}

		internal double ComputeRecentLossPressure(int sampleCap)
		{
			if (sampleCap <= 0 || _recentCombatOutcomes.Count == 0)
			{
				return 0.35;
			}

			var outcomes = _recentCombatOutcomes.ToArray();
			int take = Math.Min(sampleCap, outcomes.Length);
			int start = outcomes.Length - take;
			double weightedLosses = 0;
			double totalWeight = 0;
			for (int i = 0; i < take; i++)
			{
				bool success = outcomes[start + i];
				double recency = (double)(i + 1) / take;
				double weight = 0.7 + recency * 0.9;
				totalWeight += weight;
				if (!success)
				{
					weightedLosses += weight;
				}
			}

			return totalWeight > 0
				? Clamp01(weightedLosses / totalWeight)
				: 0.35;
		}

		internal double ComputeTargetLossPressure(int targetEntryId)
		{
			if (targetEntryId <= 0 || !_targetLearningByEntry.TryGetValue(targetEntryId, out var stats) || stats == null)
			{
				return 0.35;
			}

			double lossRate = 0.35;
			if (stats.Outcomes != null && stats.Outcomes.Count > 0)
			{
				var outcomes = stats.Outcomes.ToArray();
				int losses = outcomes.Count(x => !x);
				lossRate = (double)losses / outcomes.Length;
			}
			else if (stats.Fights > 0)
			{
				lossRate = (double)stats.Deaths / Math.Max(1, stats.Fights);
			}

			int lossStreak = WarlockTargetingService.ComputeEntryLossStreak(stats);
			double streakPressure = Clamp01((double)lossStreak / 4.0);
			double incomingPressure = Clamp01((stats.AvgIncomingDps - 1.2) / 3.2);
			double castFailPressure = Clamp01((stats.CastFailRate - 0.12) / 0.5);

			double mixed = lossRate * 0.45
				+ streakPressure * 0.25
				+ incomingPressure * 0.20
				+ castFailPressure * 0.10;

			if (stats.Fights < 3)
			{
				mixed = mixed * 0.55 + 0.35 * 0.45;
			}

			return Clamp01(mixed);
		}

		private static double Clamp01(double value)
		{
			if (value < 0)
			{
				return 0;
			}

			if (value > 1)
			{
				return 1;
			}

			return value;
		}

		internal void RecordCastLearningFromAttempt(bool success)
		{
			if (_activeFightTargetEntry <= 0)
			{
				return;
			}

			if (!_targetLearningByEntry.TryGetValue(_activeFightTargetEntry, out var stats))
			{
				stats = new NearestTargetInteractWork.TargetLearningStats();
				_targetLearningByEntry[_activeFightTargetEntry] = stats;
			}
			stats.CastAttempts++;
			if (!success)
			{
				stats.CastFails++;
			}
		}
	}
}
