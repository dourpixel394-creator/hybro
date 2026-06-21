using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpellFire.Primer.Solutions.WarlockServices;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Warlock-ротация, bandit/learning, ML-модель боя и низкоуровневые каст-хелперы.
	/// </summary>
	internal sealed partial class NearestTargetInteractWork
	{
		/// <summary>Короткое переключение target: DoT на адда, затем обязательно возврат на основную цель.</summary>
		private bool TryWarlockOffTargetDotCast(
			GameObject primary,
			GameObject secondary,
			string actionKey,
			int slot,
			params string[] spellNames)
		{
			if (primary == null || secondary == null || client?.Player == null)
			{
				return false;
			}

			bool ok = false;
			try
			{
				EnsureTargetSelected(secondary);
				FaceTarget(secondary, true, secondary.Coordinates);
				ok = TryCastScoredWithDotDebuffCheck(actionKey, slot, secondary, spellNames);
				if (ok)
				{
					ThrottledDecisionLog(
						"warlock-multidot",
						$"warlock multidot: {actionKey} add={secondary.GUID} primary={primary.GUID}",
						TimeSpan.FromMilliseconds(600));
					SetWarlockLastAction(actionKey, "pack_multidot");
					// Бандит-шаг не пишем: фичи контекста — по основной цели.
					LearningTelemetry.Log("warlock_multidot", o =>
					{
						o["action"] = actionKey;
						o["add"] = secondary.GUID;
					});
				}
			}
			finally
			{
				if (primary != null && client?.Player != null)
				{
					EnsureTargetSelected(primary);
					FaceTarget(primary, true, primary.Coordinates);
				}
			}

			return ok;
		}

		/// <summary>Распределение DoT (Corruption, опционально CoA) по аддам при подмоге / пачке. Один GCD за вызов ротации.</summary>
		private bool TryApplyWarlockMultiTargetDots(GameObject primary, DateTime now, bool shortTtk, string tacticsDotPolicy)
		{
			if (primary == null || client?.Player == null || _warlockMl == null)
			{
				return false;
			}

			if (string.Equals(RuntimeTacticsStore.NormalizeDotPolicy(tacticsDotPolicy), "none", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			if (!_warlockMl.MultiDotEnabled || shortTtk)
			{
				return false;
			}

			if (!client.Player.IsInCombat())
			{
				return false;
			}

			if (client.Player.HealthPct < _warlockMl.MultiDotMinPlayerHealthPct)
			{
				return false;
			}

			if (client.Player.MaxMana > 0 && client.Player.ManaPct < _warlockMl.MultiDotMinPlayerManaPct)
			{
				return false;
			}

			// Сначала приоритет Fear на основной — не съедать GCD (global cooldown) на дот-спред.
			int fearHpThreshold;
			int cowHpThreshold;
			double defensivePressure;
			GetAdaptiveWarlockDefensiveThresholds(primary, out fearHpThreshold, out cowHpThreshold, out defensivePressure, tacticsDotPolicy);
			if (WarlockTargetingService.IsThreatToPlayer(primary, client.Player.GUID)
				&& client.Player.HealthPct > 0
				&& client.Player.HealthPct <= fearHpThreshold)
			{
				return false;
			}

			// При высокой defensive pressure (давление по последним боям) не тратим GCD на multi-dot.
			if (defensivePressure >= 0.68
				&& WarlockTargetingService.IsThreatToPlayer(primary, client.Player.GUID)
				&& client.Player.HealthPct > 0
				&& client.Player.HealthPct <= cowHpThreshold + 4)
			{
				return false;
			}

			float radius = (float)_warlockMl.MultiDotRangedYards;
			if (CountNearbyHostileUnits(radius) < _warlockMl.MultiDotMinHostiles)
			{
				return false;
			}

			if (_warlockMl.MultiDotAfterMainHasCorruption
				&& !HasAnyAura(primary, client.Player, "Corruption", "Порча"))
			{
				return false;
			}

			if (!_warlockMl.MultiDotApplyCorruptionOnAdds && !_warlockMl.MultiDotApplyCoaOnAdds)
			{
				return false;
			}

			var secondaries = GetNearbyHostileObjectsSortedByDistance(radius, primary.GUID);

			// 1) Порча на аддов — чаще всего лучший spread для урона.
			if (_warlockMl.MultiDotApplyCorruptionOnAdds)
			{
				foreach (var sec in secondaries)
				{
					if (sec == null)
					{
						continue;
					}

					if (client.Player.GetDistance(sec) > radius)
					{
						continue;
					}

					if (!_targeting.IsWorthwhileCombatTarget(sec))
					{
						continue;
					}

					if (!WarlockRotationDotTracker.CanRecast(_warlockDots.LastCorruptionAtByTarget, sec.GUID, now)
						|| HasAnyAura(sec, client.Player, "Corruption", "Порча"))
					{
						continue;
					}

					if (TryWarlockOffTargetDotCast(primary, sec, "corruption", _warlockMl.SlotCorruption, "Corruption", "Порча"))
					{
						_warlockDots.LastCorruptionAtByTarget[sec.GUID] = now;
						return true;
					}
				}
			}

			// 2) CoA на аддов: опционально, если нужна вторая «метка» на пачку.
			if (_warlockMl.MultiDotApplyCoaOnAdds)
			{
				foreach (var sec in secondaries)
				{
					if (sec == null)
					{
						continue;
					}

					if (client.Player.GetDistance(sec) > radius)
					{
						continue;
					}

					if (!_targeting.IsWorthwhileCombatTarget(sec))
					{
						continue;
					}

					if (!WarlockRotationDotTracker.CanRecast(_warlockDots.LastCoaAtByTarget, sec.GUID, now)
						|| HasAnyAura(sec, client.Player, "Curse of Agony", "Проклятие агонии"))
					{
						continue;
					}

					if (TryWarlockOffTargetDotCast(
							primary,
							sec,
							"coa",
							_warlockMl.SlotCoa,
							"Curse of Agony",
							"Проклятие агонии"))
					{
						_warlockDots.LastCoaAtByTarget[sec.GUID] = now;
						return true;
					}
				}
			}

			return false;
		}

		private Vector3 BuildRetreatPoint(List<GameObject> nearbyHostiles)
		{
			var me = client.Player.Coordinates;
			if (nearbyHostiles == null || !nearbyHostiles.Any())
			{
				float backAngle = client.Player.Rotation + (float)Math.PI;
				return new Vector3(
					me.x + (float)Math.Cos(backAngle) * CriticalRetreatDistance,
					me.y + (float)Math.Sin(backAngle) * CriticalRetreatDistance,
					me.z);
			}

			// Отступаем от центра пачки, а не просто "назад по facing", чтобы реже упираться в тот же пак.
			float cx = 0f;
			float cy = 0f;
			foreach (var hostile in nearbyHostiles)
			{
				cx += hostile.Coordinates.x;
				cy += hostile.Coordinates.y;
			}
			cx /= nearbyHostiles.Count;
			cy /= nearbyHostiles.Count;

			float awayX = me.x - cx;
			float awayY = me.y - cy;
			float len = (float)Math.Sqrt(awayX * awayX + awayY * awayY);
			if (len < 0.001f)
			{
				float backAngle = client.Player.Rotation + (float)Math.PI;
				awayX = (float)Math.Cos(backAngle);
				awayY = (float)Math.Sin(backAngle);
			}
			else
			{
				awayX /= len;
				awayY /= len;
			}

			return new Vector3(
				me.x + awayX * CriticalRetreatDistance,
				me.y + awayY * CriticalRetreatDistance,
				me.z);
		}

		private GameObject PromoteImmediateThreatTarget(GameObject currentTarget)
		{
			if (client?.Player == null || client.ObjectManager == null)
			{
				return currentTarget;
			}

			long playerGuid = client.Player.GUID;
			bool currentIsThreat = WarlockTargetingService.IsThreatToPlayer(currentTarget, playerGuid);
			if (currentIsThreat)
			{
				return currentTarget;
			}

			var threat = client.ObjectManager
				.Where(obj => obj != null)
				.Where(obj => obj.Type == GameObjectType.Unit)
				.Where(obj => obj.Health > 0)
				.Where(obj => !_navigation.IsTargetTemporarilyIgnored(obj.GUID))
				.Where(IsAttackable)
				.Where(obj => WarlockTargetingService.IsThreatToPlayer(obj, playerGuid))
				.OrderBy(obj => client.Player.GetDistance(obj))
				.ThenBy(obj => obj.GUID)
				.FirstOrDefault();
			if (threat == null)
			{
				return currentTarget;
			}

			if (currentTarget == null || threat.GUID != currentTarget.GUID)
			{
				_targeting.CurrentTargetGuid = threat.GUID;
				interactionStarted = false;
				attackStarted = false;
				action2Pressed = false;
				inEngageMode = false;
				inRangeStableTicks = 0;
				enteredEngageAt = DateTime.UtcNow;
				SafeDebugLog($"threat-priority switch: target={threat.GUID}");
				ThrottledEnsureTargetSelected(threat);
			}

			return threat;
		}

		private bool IsRangedCombatProfile()
		{
			if (client?.Player == null)
			{
				return false;
			}

			// Классы, которые обычно ведут бой на дистанции и не должны лезть в мили по умолчанию.
			switch (client.Player.UnitClass)
			{
				case UnitClass.Warlock:
				case UnitClass.Mage:
				case UnitClass.Priest:
				case UnitClass.Hunter:
					return true;
				default:
					return false;
			}
		}

		private bool IsWarlockProfile()
		{
			return client?.Player != null && client.Player.UnitClass == UnitClass.Warlock;
		}

		private int GetWarlockExecuteHpThresholdByMode()
		{
			return WarlockActionScoreEvaluator.GetExecuteHpThreshold(_warlockLearning.CombatLearningMode);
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

		private int GetWarlockBaseFearHpThresholdByMode()
		{
			switch (_warlockLearning.CombatLearningMode)
			{
				case CombatLearningMode.Safe:
					return 45;
				case CombatLearningMode.Aggressive:
					return 28;
				default:
					return 35;
			}
		}

		private int GetWarlockBaseCowHpThresholdByMode()
		{
			switch (_warlockLearning.CombatLearningMode)
			{
				case CombatLearningMode.Safe:
					return 58;
				case CombatLearningMode.Aggressive:
					return 42;
				default:
					return 50;
			}
		}


		/// <summary>
		/// Адаптивные defensive-пороги (Fear/Cow) по последним 20 боям + статистике entry.
		/// Это добавляет «человечность»: осторожнее после неудач и увереннее при стабильных победах.
		/// </summary>
		private void GetAdaptiveWarlockDefensiveThresholds(GameObject target, out int fearHpThreshold, out int cowHpThreshold, out double defensivePressure, string tacticsDotPolicy = null)
		{
			int baseFear = GetWarlockBaseFearHpThresholdByMode();
			int baseCow = GetWarlockBaseCowHpThresholdByMode();
			int targetEntryId = target != null ? (int)target.EntryID : 0;

			double globalLossPressure = _warlockLearning.ComputeRecentLossPressure(20);
			double targetLossPressure = _warlockLearning.ComputeTargetLossPressure(targetEntryId);
			defensivePressure = Clamp01(globalLossPressure * 0.42 + targetLossPressure * 0.58);

			bool executeWindow = target != null
				&& target.HealthPct > 0
				&& target.HealthPct <= GetWarlockExecuteHpThresholdByMode() + 4;
			if (executeWindow && combatState != CombatState.Emergency)
			{
				// В окне добивания «про-игрок» чаще остаётся на DPS-линии и не уходит в лишний контроль.
				defensivePressure = Math.Max(0, defensivePressure - 0.14);
			}

			if (combatState == CombatState.Emergency)
			{
				defensivePressure = Math.Max(defensivePressure, 0.78);
			}

			int fearDelta = (int)Math.Round((defensivePressure - 0.34) * 20.0);
			int cowDelta = (int)Math.Round((defensivePressure - 0.30) * 18.0);

			fearHpThreshold = Math.Max(22, Math.Min(66, baseFear + fearDelta));
			cowHpThreshold = Math.Max(34, Math.Min(72, baseCow + cowDelta));
			ApplyTacticsDotPolicyToDefensiveThresholds(ref fearHpThreshold, ref cowHpThreshold, tacticsDotPolicy);
		}

		/// <summary>Корректирует пороги Fear/Cow по dotPolicy из tactics.json (safe = осторожнее, aggressive = дольше держим DPS).</summary>
		private static void ApplyTacticsDotPolicyToDefensiveThresholds(ref int fearHpThreshold, ref int cowHpThreshold, string tacticsDotPolicy)
		{
			switch (RuntimeTacticsStore.NormalizeDotPolicy(tacticsDotPolicy ?? "safe"))
			{
				case "safe":
					fearHpThreshold = Math.Min(66, fearHpThreshold + 8);
					cowHpThreshold = Math.Min(72, cowHpThreshold + 6);
					break;
				case "aggressive":
					fearHpThreshold = Math.Max(22, fearHpThreshold - 6);
					cowHpThreshold = Math.Max(34, cowHpThreshold - 4);
					break;
				case "none":
					fearHpThreshold = Math.Max(22, fearHpThreshold - 4);
					cowHpThreshold = Math.Max(34, cowHpThreshold - 3);
					break;
			}
		}

		/// <summary>При пачке периодически перетаргет ближайшего (часто ближе к кастеру), без спама.</summary>
		private void TryWarlockPackRetargetThrottled(GameObject currentTarget)
		{
			if (currentTarget == null || client?.Player == null || !IsWarlockProfile())
			{
				return;
			}

			if (!client.Player.IsInCombat())
			{
				return;
			}

			int h = CountNearbyHostileUnits(18f);
			if (h < _warlockMl.PackRetabMinHostiles)
			{
				return;
			}

			int packRetabMs = CapCombatDelayMs(_warlockMl.PackRetabCooldownMs);
			if (DateTime.UtcNow - lastPackRetabAt < TimeSpan.FromMilliseconds(packRetabMs))
			{
				return;
			}

			lastPackRetabAt = DateTime.UtcNow;
			try
			{
				client.ExecLua("TargetNearestEnemy()");
			}
			catch
			{
			}

			ThrottledEnsureTargetSelected(currentTarget);
			LearningTelemetry.Log("pack_retab", o =>
			{
				o["hostiles18"] = h;
			});
		}

		private void LogWarlockRotationSnapshot(GameObject target, DateTime now)
		{
			if (client?.Player == null || target == null)
			{
				return;
			}

			if (lastWarlockSnapshotAt != DateTime.MinValue && now - lastWarlockSnapshotAt < WarlockSnapshotInterval)
			{
				return;
			}
			lastWarlockSnapshotAt = now;

			float distance = client.Player.GetDistance(target);
			bool shortTtk = IsLikelyShortTtkTarget(target);
			bool targetCasting = target.CastingSpellId != 0 || target.ChannelSpellId != 0;
			bool threat = WarlockTargetingService.IsThreatToPlayer(target, client.Player.GUID);
			int targetEntryId = (int)target.EntryID;
			int targetSamples = _warlockLearning.TargetLearningByEntry.TryGetValue(targetEntryId, out var targetStats) ? targetStats.Outcomes.Count : 0;
			double avgTtk = targetStats?.AvgTtk ?? 0;
			double avgIncomingDps = targetStats?.AvgIncomingDps ?? 0;
			double castFailRate = targetStats?.CastFailRate ?? 0;
			SafeDebugLog(
				$"warlock snapshot: state={combatState.ToString().ToLowerInvariant()}, hp={client.Player.HealthPct}, mana={client.Player.ManaPct}, target={target.GUID}, entry={targetEntryId}, targetHp={target.HealthPct}, dist={distance:F1}, ttk={(shortTtk ? "short" : "long")}, mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()}, targetSamples={targetSamples}, avgTtk={avgTtk:F1}, avgIncomingDps={avgIncomingDps:F1}, castFailRate={castFailRate:F2}, threat={(threat ? 1 : 0)}, targetCast={(targetCasting ? 1 : 0)}, lastAction={warlockLastAction}, why={warlockLastActionReason}");
		}

		private void LogCombatStateTransition(GameObject target, float distance)
		{
			if (combatState == lastCombatState)
			{
				return;
			}

			var now = DateTime.UtcNow;
			double prevDuration = combatStateSince == DateTime.MinValue ? 0 : (now - combatStateSince).TotalSeconds;
			int entry = target != null ? (int)target.EntryID : 0;
			double avgTtk = 0;
			double avgIncomingDps = 0;
			if (entry > 0 && _warlockLearning.TargetLearningByEntry.TryGetValue(entry, out var stats))
			{
				avgTtk = stats.AvgTtk;
				avgIncomingDps = stats.AvgIncomingDps;
			}

			SafeDebugLog(
				$"state transition: {lastCombatState.ToString().ToLowerInvariant()} -> {combatState.ToString().ToLowerInvariant()}, prevFor={prevDuration:F1}s, target={(target?.GUID ?? 0)}, entry={entry}, dist={distance:F1}, hp={client?.Player?.HealthPct ?? -1}, mana={client?.Player?.ManaPct ?? -1}, avgTtk={avgTtk:F1}, avgIncomingDps={avgIncomingDps:F1}, mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()}");
			lastCombatState = combatState;
			combatStateSince = now;
		}

		private void TryLogCombatEvents(GameObject currentTarget, float distance)
		{
			if (!CombatEventsJsonl.IsReady || client?.Player == null || currentTarget == null)
			{
				return;
			}

			var tacticVersion = _runtimeTactics.GetActiveTacticsVersionLabel();
			if (_combatEventsPrevTargetGuid != 0 && _combatEventsPrevTargetGuid != currentTarget.GUID)
			{
				CombatEventsJsonl.Log("target_switch", client, currentTarget, distance, tacticVersion, o =>
				{
					o["reason"] = "target_changed";
					o["fromGuid"] = _combatEventsPrevTargetGuid;
					o["toGuid"] = currentTarget.GUID;
				});
			}

			bool intense = combatState == CombatState.Sustain
				|| combatState == CombatState.Burst
				|| combatState == CombatState.Emergency;
			if (intense && _combatEventsCombatStartEmittedGuid != currentTarget.GUID)
			{
				CombatEventsJsonl.Log("combat_start", client, currentTarget, distance, tacticVersion, o =>
				{
					o["dotPolicy"] = _runtimeTactics.GetEffectiveDotPolicy("safe", currentTarget);
					var rot = _runtimeTactics.GetEffectiveRotation(currentTarget);
					if (rot.Count > 0)
					{
						o["rotation"] = new JArray(rot);
					}
				});
				_combatEventsCombatStartEmittedGuid = currentTarget.GUID;
			}

			bool tickEligible = intense || combatState == CombatState.Approach;
			if (tickEligible && client.Player.IsInCombat())
			{
				var now = DateTime.UtcNow;
				if (_lastCombatEventsTickAt == DateTime.MinValue || now - _lastCombatEventsTickAt >= CombatEventsTickInterval)
				{
					_lastCombatEventsTickAt = now;
					CombatEventsJsonl.Log("combat_tick", client, currentTarget, distance, tacticVersion, o =>
					{
						o["reason"] = combatState.ToString().ToLowerInvariant();
						o["dotPolicy"] = _runtimeTactics.GetEffectiveDotPolicy("safe", currentTarget);
						o["engageDistance"] = Math.Round(_resolvedRangedEngageDistance, 2);
						o["disengageDistance"] = Math.Round(_resolvedRangedDisengageDistance, 2);
					});
				}
			}

			_combatEventsPrevTargetGuid = currentTarget.GUID;
		}

		private void SetWarlockLastAction(string action, string reason)
		{
			var now = DateTime.UtcNow;
			double dt = warlockLastActionAt == DateTime.MinValue ? 0 : (now - warlockLastActionAt).TotalMilliseconds;
			warlockLastAction = string.IsNullOrWhiteSpace(action) ? "none" : action;
			warlockLastActionReason = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason;
			warlockLastActionAt = now;
			TryLogFightFirstAction(warlockLastAction, warlockLastActionReason, now);
			if (string.Equals(warlockLastAction, "fear", StringComparison.OrdinalIgnoreCase))
			{
				warlockLastFearAt = warlockLastActionAt;
				warlockFearCastHpAt = client?.Player?.HealthPct ?? -1;
			}
			else if (!string.Equals(warlockLastAction, "fear_then_los", StringComparison.OrdinalIgnoreCase))
			{
				warlockFearLosMacroChainCount = 0;
				warlockLastFearLosMacroTargetGuid = 0;
			}

			if (!string.Equals(warlockLastAction, "panic_disengage", StringComparison.OrdinalIgnoreCase))
			{
				warlockPanicDisengageChainCount = 0;
				warlockLastPanicDisengageTargetGuid = 0;
			}

			if (dt > 0 && !string.Equals(warlockLastAction, "none", StringComparison.OrdinalIgnoreCase))
			{
				LearningTelemetry.Log("action_timing", o =>
				{
					o["action"] = warlockLastAction;
					o["why"] = warlockLastActionReason;
					o["sincePrevActionMs"] = dt;
					o["state"] = combatState.ToString().ToLowerInvariant();
					o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
					o["meleeTimeSec"] = _warlockLearning.BanditFightMeleeSeconds;
					o["emergencySec"] = _warlockLearning.BanditFightEmergencySeconds;
				});
			}

			TryLogCombatSpellCastForDecision(warlockLastAction, warlockLastActionReason, now);
		}

		/// <summary>
		/// Единая точка для LLM: <c>spell_cast</c> в combat_events с reason из ротации (совпадает с <see cref="ScoredAction.Reason"/> / макросами).
		/// </summary>
		private void TryLogCombatSpellCastForDecision(string action, string reason, DateTime nowUtc)
		{
			if (!CombatEventsJsonl.IsReady || client?.Player == null)
			{
				return;
			}

			if (string.Equals(action, "none", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(reason, "init", StringComparison.OrdinalIgnoreCase))
			{
				return;
			}

			if (string.Equals(action, "none", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(reason, "no_cast_available", StringComparison.OrdinalIgnoreCase))
			{
				if (_lastCombatEventNoCastLoggedAt != DateTime.MinValue
					&& (nowUtc - _lastCombatEventNoCastLoggedAt).TotalSeconds < 4)
				{
					return;
				}

				_lastCombatEventNoCastLoggedAt = nowUtc;
			}

			var target = GetCurrentTargetObject();
			float dist = target != null ? client.Player.GetDistance(target) : 0f;
			var tacticVersion = _runtimeTactics.GetActiveTacticsVersionLabel();
			CombatEventsJsonl.Log("spell_cast", client, target, dist, tacticVersion, o =>
			{
				o["reason"] = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason;
				o["action"] = string.IsNullOrWhiteSpace(action) ? "none" : action;
				o["combatState"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
				o["dotPolicy"] = _runtimeTactics.GetEffectiveDotPolicy("safe", target);
				int sid = client.Player.CastingSpellId != 0
					? client.Player.CastingSpellId
					: client.Player.ChannelSpellId;
				if (sid != 0)
				{
					o["spellId"] = sid;
				}
			});
		}

		/// <param name="precomputedBanditR">Награда, посчитанная до Finalize (пока не сброшены тайминги боя).</param>
		private void TryCompleteBanditLearningEpisode(bool success, double? precomputedBanditR) =>
			_warlockLearning.TryCompleteBanditLearningEpisode(success, precomputedBanditR, client);

		private void ResetBanditFightStateForTargetLoss() => _warlockLearning.ResetBanditFightStateForTargetLoss();

		private void BuildBanditSnapshot(GameObject target, float distance, out string contextKey, out double[] features)
		{
			_warlockLearning.BuildBanditSnapshot(
				client,
				target,
				distance,
				combatState,
				CountNearbyHostileUnits(18f),
				(t, c) => IsLikelyShortTtkTarget(t),
				warlockLastFearAt,
				warlockFearCastHpAt,
				out contextKey,
				out features);
		}

		private void RecordBanditLearningStep(string actionKey, string contextKey, IReadOnlyList<double> features) =>
			_warlockLearning.RecordBanditLearningStep(actionKey, contextKey, features);

		private void ApplyBanditBonusesToScoredActions(IList<ScoredAction> list, string contextKey, IReadOnlyList<double> features) =>
			_warlockLearning.ApplyBanditBonusesToScoredActions(list, contextKey, features);

		private void RegisterCombatOutcome(bool success, string outcome, int targetEntryId = 0)
		{
			_warlockLearning.RegisterCombatOutcome(client, success, outcome, targetEntryId, warlockLastAction, warlockLastActionReason);
			if (!CombatEventsJsonl.IsReady)
			{
				return;
			}

			var tacticVersion = _runtimeTactics.GetActiveTacticsVersionLabel();
			if (success && string.Equals(outcome, "kill", StringComparison.OrdinalIgnoreCase))
			{
				var t = GetCurrentTargetObject();
				if (t == null && _targeting.LearningLastTargetGuid != 0)
				{
					t = client.ObjectManager?.FirstOrDefault(o => o != null && o.GUID == _targeting.LearningLastTargetGuid);
				}

				float dist = t != null && client.Player != null ? client.Player.GetDistance(t) : 0f;
				CombatEventsJsonl.Log("combat_end", client, t, dist, tacticVersion, o =>
				{
					o["reason"] = "target_dead";
				});
				ClearCombatEventsCombatStartToken();
			}
			else if (!success && string.Equals(outcome, "death", StringComparison.OrdinalIgnoreCase))
			{
				var t = GetCurrentTargetObject();
				float dist = t != null && client.Player != null ? client.Player.GetDistance(t) : 0f;
				CombatEventsJsonl.Log("death", client, t, dist, tacticVersion, o =>
				{
					o["reason"] = "player_death";
				});
				ClearCombatEventsCombatStartToken();
			}
		}

		private void ClearCombatEventsCombatStartToken()
		{
			_combatEventsCombatStartEmittedGuid = 0;
		}

		private void UpdateFightTracking(GameObject target) =>
			_warlockLearning.UpdateFightTracking(client, target, combatState, yards => CountNearbyHostileUnits(yards), LogFightPrelude);

		private bool IsLikelyShortTtkTarget(GameObject target) =>
			_warlockLearning.IsLikelyShortTtkTarget(target, client);

		private bool IsCurrentTargetDotReadyForWarlock(GameObject target, DateTime now)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			// "Готова под DoT": на цели еще нет ключевых DoT и можно их вешать по recast-окну.
			return WarlockRotationDotTracker.CanRecast(_warlockDots.LastCorruptionAtByTarget, target.GUID, now)
				&& !HasAnyAura(target, client.Player, "Corruption", "Порча")
				&& WarlockRotationDotTracker.CanRecast(_warlockDots.LastCoaAtByTarget, target.GUID, now)
				&& !HasAnyAura(target, client.Player, "Curse of Agony", "Проклятие агонии");
		}

		private int BuildWarlockRetargetPriorityScore(GameObject target, float distance, bool threatToPlayer, bool dangerousCast, bool dotReady)
		{
			if (target == null)
			{
				return Int32.MinValue;
			}

			int score = 0;
			if (threatToPlayer)
			{
				score += 140;
			}

			if (dangerousCast)
			{
				score += 90;
			}

			if (dotReady)
			{
				score += 45;
			}

			score += BuildWarlockRetargetRiskToTimeBonus(target, threatToPlayer, dangerousCast);

			// Добивание (execute window): при низком HP приоритетим быстрое убийство.
			int executeThreshold = GetWarlockExecuteHpThresholdByMode();
			if (target.HealthPct > 0 && target.HealthPct <= executeThreshold)
			{
				score += 70;
			}

			// Чуть предпочитаем ближние цели при прочих равных.
			score += Math.Max(0, 40 - (int)Math.Round(distance));

			// Исторически "больно бьющие" entry поднимаем выше.
			int entry = (int)target.EntryID;
			if (entry > 0 && _warlockLearning.TargetLearningByEntry.TryGetValue(entry, out var stats) && stats != null && stats.Fights >= 2)
			{
				if (stats.AvgIncomingDps > 1.6)
				{
					score += 24;
				}

				if (stats.CastFailRate < 0.18)
				{
					score += 12;
				}
			}

			return score;
		}

		/// <summary>
		/// Risk-to-time ratio (риск/время убийства): при прочих равных фокусим цель,
		/// которая наносит больше угрозы за более короткое ожидаемое TTK.
		/// </summary>
		private int BuildWarlockRetargetRiskToTimeBonus(GameObject target, bool threatToPlayer, bool dangerousCast)
		{
			if (target == null)
			{
				return 0;
			}

			double incoming = 0.9;
			double ttk = target.HealthPct > 0
				? Math.Max(1.2, target.HealthPct / 11.0)
				: 3.0;

			int entryId = (int)target.EntryID;
			if (entryId > 0 && _warlockLearning.TargetLearningByEntry.TryGetValue(entryId, out var stats) && stats != null)
			{
				if (stats.AvgIncomingDps > 0)
				{
					incoming = stats.AvgIncomingDps;
				}

				if (stats.AvgTtk > 0.1)
				{
					ttk = stats.AvgTtk;
				}

				incoming += Math.Max(0, stats.CastFailRate - 0.1) * 1.4;
				incoming += Math.Min(1.4, WarlockTargetingService.ComputeEntryLossStreak(stats) * 0.22);
			}

			if (dangerousCast)
			{
				incoming += 1.35;
			}

			if (threatToPlayer)
			{
				incoming += 0.8;
			}

			double ratio = incoming / Math.Max(0.8, ttk);
			int bonus = (int)Math.Round(ratio * 34.0);
			return Math.Max(0, Math.Min(74, bonus));
		}

		private int ComputeWarlockRetargetHysteresis(GameObject currentTarget, int hostiles)
		{
			int hysteresis = 22;
			if (currentTarget == null || client?.Player == null)
			{
				return hysteresis;
			}

			if (currentTarget.HealthPct > 0 && currentTarget.HealthPct <= GetWarlockExecuteHpThresholdByMode() + 4)
			{
				// Если текущая цель почти умирает, «про» чаще дожимает её, а не флапает target.
				hysteresis += 14;
			}

			if (client.Player.IsCastingOrChanneling())
			{
				hysteresis += 8;
			}

			if (hostiles <= _warlockMl.PackRetabMinHostiles)
			{
				hysteresis += 5;
			}

			if (warlockLastActionAt != DateTime.MinValue && DateTime.UtcNow - warlockLastActionAt < TimeSpan.FromMilliseconds(650))
			{
				hysteresis += 6;
			}

			return Math.Max(14, Math.Min(52, hysteresis));
		}

		private bool TrySmartRetargetForWarlockPack(GameObject currentTarget, DateTime now)
		{
			if (!IsWarlockProfile() || currentTarget == null || client?.Player == null || client.ObjectManager == null)
			{
				return false;
			}

			// Не дёргаем таргет слишком часто и не вмешиваемся в pre-combat.
			if (!client.Player.IsInCombat())
			{
				return false;
			}

			if (now - lastPackRetabAt < CapCombatDelay(TimeSpan.FromMilliseconds(_warlockMl.PackRetabCooldownMs)))
			{
				return false;
			}

			int hostiles = CountNearbyHostileUnits(18f);
			if (hostiles < _warlockMl.PackRetabMinHostiles)
			{
				return false;
			}

			float currentDistance = client.Player.GetDistance(currentTarget);
			bool currentThreat = WarlockTargetingService.IsThreatToPlayer(currentTarget, client.Player.GUID);
			bool currentDangerousCast = _targeting.IsBanditDangerousEnemyCast(currentTarget);
			bool currentDotReady = IsCurrentTargetDotReadyForWarlock(currentTarget, now);
			int currentPriority = BuildWarlockRetargetPriorityScore(currentTarget, currentDistance, currentThreat, currentDangerousCast, currentDotReady);
			int hysteresis = ComputeWarlockRetargetHysteresis(currentTarget, hostiles);

			GameObject best = currentTarget;
			int bestPriority = currentPriority;
			float bestDistance = currentDistance;
			foreach (var obj in client.ObjectManager)
			{
				if (obj == null || obj.Type != GameObjectType.Unit || obj.Health <= 0)
				{
					continue;
				}

				if (obj.GUID == currentTarget.GUID || !IsAttackable(obj))
				{
					continue;
				}

				float d = client.Player.GetDistance(obj);
				if (d > Math.Max(_resolvedRangedEngageDistance + 6f, 34f))
				{
					continue;
				}

				if (_navigation.IsTargetTemporarilyIgnored(obj.GUID))
				{
					continue;
				}

				bool threat = WarlockTargetingService.IsThreatToPlayer(obj, client.Player.GUID);
				bool dangerousCast = _targeting.IsBanditDangerousEnemyCast(obj);
				bool dotReady = IsCurrentTargetDotReadyForWarlock(obj, now);
				int pr = BuildWarlockRetargetPriorityScore(obj, d, threat, dangerousCast, dotReady);

				// Гистерезис против флаппинга: чтобы перескочить на новую цель,
				// она должна быть заметно приоритетнее текущей.
				bool urgentSwitch = (threat || dangerousCast) && !currentThreat;
				int requiredDelta = urgentSwitch ? Math.Max(10, hysteresis - 10) : hysteresis;
				bool significantlyBetter = pr >= bestPriority + requiredDelta;
				if (significantlyBetter || (pr == bestPriority && d + 1.2f < bestDistance))
				{
					best = obj;
					bestPriority = pr;
					bestDistance = d;
				}
			}

			if (best == null || best.GUID == currentTarget.GUID)
			{
				return false;
			}

			lastPackRetabAt = now;
			_targeting.CurrentTargetGuid = best.GUID;
			interactionStarted = false;
			attackStarted = false;
			action2Pressed = false;
			inEngageMode = false;
			inRangeStableTicks = 0;
			enteredEngageAt = now;
			PrimeAttackValidation(best);
			ThrottledEnsureTargetSelected(best);
			SafeDebugLog($"warlock smart-retarget: {currentTarget.GUID} -> {best.GUID}, prio {currentPriority}->{bestPriority}, dist {currentDistance:F1}->{bestDistance:F1}, hysteresis={hysteresis}");
			LearningTelemetry.Log("pack_smart_retarget", o =>
			{
				o["from"] = currentTarget.GUID;
				o["to"] = best.GUID;
				o["fromPriority"] = currentPriority;
				o["toPriority"] = bestPriority;
				o["fromDist"] = Math.Round(currentDistance, 2);
				o["toDist"] = Math.Round(bestDistance, 2);
				o["hostiles18"] = hostiles;
				o["hysteresis"] = hysteresis;
			});
			return true;
		}

		/// <summary>Macro: emergency disengage = Fear, затем быстрый отход/LoS.</summary>
		private bool TryMacroPanicDisengage(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			var now = DateTime.UtcNow;
			bool sameTargetChain = warlockLastPanicDisengageTargetGuid == target.GUID;
			if (sameTargetChain)
			{
				var chainStepMs = Math.Min(3, warlockPanicDisengageChainCount) * 1800;
				var macroCooldownMs = CapCombatDelayMs((int)WarlockPanicDisengageBaseCooldown.TotalMilliseconds + chainStepMs);
				if ((now - warlockLastPanicDisengageAt).TotalMilliseconds < macroCooldownMs)
				{
					return false;
				}
			}

			var maxFearDistance = _resolvedRangedEngageDistance + 2.0f;
			if (distance > maxFearDistance)
			{
				ThrottledDecisionLog(
					"warlock-panic-skip-distance",
					$"warlock skip panic_disengage: target={target.GUID}, dist={distance:F1}, max={maxFearDistance:F1}",
					TimeSpan.FromMilliseconds(900));
				return false;
			}

			bool fear = TryCastByNameOrSlotVerified(_warlockMl.SlotFear, target, 110, new[] { "Fear", "Страх" }, "Fear", "Страх");
			if (fear)
			{
				MarkFearCastFromMacro();
				warlockLastPanicDisengageAt = now;
				warlockLastPanicDisengageTargetGuid = target.GUID;
				warlockPanicDisengageChainCount = sameTargetChain ? (warlockPanicDisengageChainCount + 1) : 1;
				warlockPanicDisengageNoEffectStreak = 0;
				SetWarlockLastAction("panic_disengage", "macro_emergency_disengage");
				_ = TryHandleWarlockDangerousCast(target, distance);
				LearningTelemetry.Log("macro_action", o =>
				{
					o["macro"] = "panic_disengage";
					o["target"] = target.GUID;
					o["distance"] = distance;
				});
				return true;
			}

			warlockPanicDisengageNoEffectStreak++;
			bool kite = TryHandleWarlockRealisticKite(target, distance);
			if (warlockPanicDisengageNoEffectStreak >= 3)
			{
				warlockPanicDisengageNoEffectStreak = 0;
				_navigation.TryRepositionForTargetLos(target, "panic_disengage_no_effect");
				SafeDebugLog($"panic disengage fallback: forced los reposition target={target.GUID}, dist={distance:F1}");
				LearningTelemetry.Log("macro_fallback", o =>
				{
					o["macro"] = "panic_disengage";
					o["outcome"] = "forced_los_reposition";
					o["target"] = target.GUID;
					o["distance"] = Math.Round(distance, 2);
				});
				return true;
			}

			return kite;
		}

		/// <summary>Macro: Fear + LoS reposition (позиционирование через line of sight).</summary>
		private bool TryMacroFearThenLos(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			var now = DateTime.UtcNow;
			var sameTargetChain = warlockLastFearLosMacroTargetGuid == target.GUID;
			if (sameTargetChain)
			{
				var chainStepMs = Math.Min(3, warlockFearLosMacroChainCount) * 1800;
				var macroCooldownMs = CapCombatDelayMs((int)WarlockFearLosMacroBaseCooldown.TotalMilliseconds + chainStepMs);
				if ((now - warlockLastFearLosMacroAt).TotalMilliseconds < macroCooldownMs)
				{
					return false;
				}
			}

			var maxFearDistance = _resolvedRangedEngageDistance + 2.5f;
			if (distance > maxFearDistance)
			{
				ThrottledDecisionLog(
					"warlock-fear-los-skip-distance",
					$"warlock skip fear_then_los: target={target.GUID}, dist={distance:F1}, max={maxFearDistance:F1}",
					TimeSpan.FromMilliseconds(900));
				return false;
			}

			if (!TryCastByNameOrSlotVerified(_warlockMl.SlotFear, target, 110, new[] { "Fear", "Страх" }, "Fear", "Страх"))
			{
				return false;
			}

			MarkFearCastFromMacro();
			warlockLastFearLosMacroAt = now;
			warlockLastFearLosMacroTargetGuid = target.GUID;
			warlockFearLosMacroChainCount = sameTargetChain ? (warlockFearLosMacroChainCount + 1) : 1;
			_ = TryHandleWarlockDangerousCast(target, distance);
			SetWarlockLastAction("fear_then_los", "macro_fear_los");
			LearningTelemetry.Log("macro_action", o =>
			{
				o["macro"] = "fear_then_los";
				o["target"] = target.GUID;
				o["distance"] = distance;
			});
			return true;
		}

		/// <summary>Macro: Curse of Weakness + шаг кайта.</summary>
		private bool TryMacroCowThenKite(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			bool cow = TryCastByNameOrSlotVerified(
				_warlockMl.SlotCow,
				target,
				90,
				new[] { "Curse of Weakness", "Проклятие слабости" },
				"Curse of Weakness",
				"Проклятие слабости");
			bool kite = TryHandleWarlockRealisticKite(target, distance);
			if (cow || kite)
			{
				SetWarlockLastAction("cow_then_kite", "macro_cow_kite");
				LearningTelemetry.Log("macro_action", o =>
				{
					o["macro"] = "cow_then_kite";
					o["target"] = target.GUID;
					o["distance"] = distance;
					o["cow"] = cow ? 1 : 0;
					o["kite"] = kite ? 1 : 0;
				});
				return true;
			}

			return false;
		}

		private CombatState DetermineCombatState(GameObject target, float distance, float engageDistance, int maxHostilesBeforeRetreat)
		{
			if (client?.Player == null)
			{
				return CombatState.Search;
			}

			bool deadOrGhost = client.Player.Health <= 0
				|| ParseLuaInt(client.ExecLuaAndGetResult("sf_isDeadOrGhost = UnitIsDeadOrGhost('player') and 1 or 0", "sf_isDeadOrGhost"), 0) == 1;
			if (deadOrGhost)
			{
				return CombatState.CorpseRun;
			}

			if (target == null || !IsTargetValid(target))
			{
				return CombatState.Search;
			}

			int hostile = CountNearbyHostileUnits(18f);
			int hostilesCeil = Math.Max(1, maxHostilesBeforeRetreat);
			bool immediateMeleeThreat = target != null
				&& WarlockTargetingService.IsThreatToPlayer(target, client.Player.GUID)
				&& distance <= (float)_warlockMl.NoKiteMeleeDistance + 0.9f;
			if (client.Player.HealthPct > 0 && (client.Player.HealthPct <= 30 || hostile >= hostilesCeil))
			{
				return CombatState.Emergency;
			}
			if (immediateMeleeThreat)
			{
				return CombatState.Emergency;
			}

			if (!client.Player.IsInCombat() || distance > engageDistance)
			{
				return CombatState.Approach;
			}

			return IsLikelyShortTtkTarget(target) ? CombatState.Burst : CombatState.Sustain;
		}

		private bool TryHandleWarlockDangerousCast(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			bool dangerousCast = target.CastingSpellId != 0 || target.ChannelSpellId != 0;
			if (!dangerousCast || !WarlockTargetingService.IsThreatToPlayer(target, client.Player.GUID))
			{
				return false;
			}

			ThrottledDecisionLog(
				"warlock-danger-cast",
				$"warlock danger: target casting spellId={target.CastingSpellId}, channelId={target.ChannelSpellId}, dist={distance:F1}");

			float rng = _resolvedRangedEngageDistance;
			// 1) Fear в радиусе каста
			if (distance <= rng + 1.5f
				&& TryCastByNameOrSlot(_warlockMl.SlotFear, "Fear", "Страх"))
			{
				ThrottledDecisionLog("warlock-danger-response-fear", $"warlock response: Fear on caster target={target.GUID}");
				SetWarlockLastAction("fear", "dangerous_enemy_cast");
				return true;
			}

			// 2) На whitelisted / channel — добивание SB (ротационный nuke, не interrupt)
			bool nukePrio = target.ChannelSpellId != 0 || _targeting.IsBanditDangerousEnemyCast(target);
			if (nukePrio
				&& distance <= rng + 2.5f
				&& TryCastByNameOrSlot(_warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы"))
			{
				ThrottledDecisionLog("warlock-danger-response-sb", $"warlock response: Shadow Bolt on dangerous target={target.GUID}");
				SetWarlockLastAction("shadow_bolt", "dangerous_enemy_cast");
				return true;
			}

			// 3) LoS / отход — предсказуемый strafe-угол
			var me = client.Player.Coordinates;
			var enemy = target.Coordinates;
			float angleAway = enemy.AngleBetween(me);
			float side = (target.GUID % 2L == 0) ? 1f : -1f;
			float step = (float)_warlockMl.KiteStepDistance + (float)_warlockMl.DangerLosExtraStep;
			float losAngle = angleAway + side * ToRadians((float)_warlockMl.DangerStrafeAngleDeg);
			var losPoint = new Vector3(
				me.x + (float)Math.Cos(losAngle) * step,
				me.y + (float)Math.Sin(losAngle) * step,
				me.z);
			_navigation.ThrottledNavigate(losPoint);
			ThrottledDecisionLog("warlock-danger-response-los", $"warlock response: los reposition target={target.GUID}");
			SetWarlockLastAction("los_move", "dangerous_enemy_cast");
			// Не глотаем тик: иначе при неудачном Fear/SB бот только шагает и никогда не доходит до ротации.
			return false;
		}

		/// <summary>
		/// Предиктивный anti-kite micro-step на кастерах: небольшой шаг вбок/радиально
		/// до полного срыва LoS, чтобы держать стабильное pressure как у опытного игрока.
		/// </summary>
		private bool TryHandleWarlockCasterMicroStep(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			if (!client.Player.IsInCombat() || combatState == CombatState.Emergency)
			{
				return false;
			}

			bool casterPressure = target.CastingSpellId != 0 || target.ChannelSpellId != 0;
			if (!casterPressure || !WarlockTargetingService.IsThreatToPlayer(target, client.Player.GUID))
			{
				return false;
			}

			if (distance <= (float)_warlockMl.NoKiteMeleeDistance + 1.0f)
			{
				return false;
			}

			if (warlockLastCasterMicroStepAt != DateTime.MinValue
				&& DateTime.UtcNow - warlockLastCasterMicroStepAt < WarlockCasterMicroStepInterval)
			{
				return false;
			}

			float ranged = _resolvedRangedEngageDistance;
			bool losBlocked = IsCurrentTargetLineOfSightBlocked();
			bool nearRangeEdge = distance >= ranged - 1.8f;
			if (!losBlocked && !nearRangeEdge)
			{
				return false;
			}

			var me = client.Player.Coordinates;
			var enemy = target.Coordinates;
			float angleToEnemy = me.AngleBetween(enemy);
			long sideSeed = target.GUID + (DateTime.UtcNow.Second / 2);
			float side = (sideSeed % 2L == 0) ? 1f : -1f;
			float sideAngle = angleToEnemy + side * ToRadians(26f);
			float sideStep = losBlocked ? 3.8f : 2.9f;
			float radialStep = distance > ranged + 1.8f ? 0.9f : -0.45f;
			var microPoint = new Vector3(
				me.x + (float)Math.Cos(sideAngle) * sideStep + (float)Math.Cos(angleToEnemy) * radialStep,
				me.y + (float)Math.Sin(sideAngle) * sideStep + (float)Math.Sin(angleToEnemy) * radialStep,
				me.z);

			_navigation.ThrottledNavigate(microPoint);
			warlockLastCasterMicroStepAt = DateTime.UtcNow;
			ThrottledDecisionLog(
				"warlock-caster-micro-step",
				$"warlock anti-kite micro-step: target={target.GUID}, dist={distance:F1}, los={(losBlocked ? 1 : 0)}",
				TimeSpan.FromMilliseconds(700));
			LearningTelemetry.Log("warlock_micro_step", o =>
			{
				o["target"] = target.GUID;
				o["entry"] = (int)target.EntryID;
				o["dist"] = Math.Round(distance, 2);
				o["losBlocked"] = losBlocked ? 1 : 0;
			});
			return false;
		}

		private bool TryHandleWarlockRealisticKite(GameObject target, float distance)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			if (!WarlockTargetingService.IsThreatToPlayer(target, client.Player.GUID))
			{
				return false;
			}

			// Пока не сделали первое действие в текущем бою — не убегаем, иначе получаем "бег под ударами без ответа".
			if (!activeFightFirstActionLogged)
			{
				return false;
			}

			// Если враг уже в упоре, кайтинг обычно вреден: теряем каст-окна и затягиваем бой.
			// В этой зоне лучше стоять и добивать цель.
			if (distance <= (float)_warlockMl.NoKiteMeleeDistance)
			{
				ThrottledDecisionLog("warlock-kite-skip-melee", $"warlock kite skip: dist={distance:F1}, reason=melee_commit");
				return false;
			}

			// Кайтинг: зона «поджал дистанцию» — см. config (kiteStartDistance, tooCloseDistance, preferredRanged)
			if (distance > (float)_warlockMl.KiteStartDistance || distance >= (float)_warlockMl.TooCloseDistance)
			{
				return false;
			}

			// Ограничиваем частоту микрошагов, чтобы не получить бесконечный "бег вместо каста".
			if (warlockLastKiteAt != DateTime.MinValue && DateTime.UtcNow - warlockLastKiteAt < CapCombatDelay(WarlockKiteInterval))
			{
				return false;
			}

			// Реалистичный kiting (удержание дистанции): мягкий шаг назад+вбок,
			// без телепортации и без резкого "пиления" на месте.
			var me = client.Player.Coordinates;
			var enemy = target.Coordinates;
			float angleAway = enemy.AngleBetween(me);
			float strafeSign = _warlockMl.KiteUseDeterministicStrafe
				? (target.GUID % 2L == 0 ? 1f : -1f)
				: (SFUtil.RandomGenerator.Next(0, 2) == 0 ? 1f : -1f);
			float kiteAngle = angleAway + strafeSign * ToRadians((float)_warlockMl.KiteStrafeAngleDeg);
			float step = (float)_warlockMl.KiteStepDistance;
			var kitePoint = new Vector3(
				me.x + (float)Math.Cos(kiteAngle) * step,
				me.y + (float)Math.Sin(kiteAngle) * step,
				me.z);
			_navigation.ThrottledNavigate(kitePoint);
			warlockLastKiteAt = DateTime.UtcNow;
			ThrottledDecisionLog("warlock-kite", $"warlock kite: dist={distance:F1}, target={target.GUID}");
			SetWarlockLastAction("kite_move", "too_close");
			return false;
		}

		private bool TryCastScored(string actionKey, int slot, params string[] spellNames)
		{
			if (IsSpellTemporarilyBanned(actionKey))
			{
				// В emergency не блокируем ключевые защитные/burst-касты локальным anti-stuck баном.
				if (!(combatState == CombatState.Emergency
					&& (actionKey == "shadow_bolt" || actionKey == "fear" || actionKey == "cow")))
				{
					return false;
				}
			}

			bool casted = TryCastByNameOrSlotVerified(slot, null, 90, null, spellNames);
			RecordSpellCastResult(actionKey, casted);
			return casted;
		}

		private void MarkFearCastFromMacro()
		{
			warlockLastFearAt = DateTime.UtcNow;
			warlockFearCastHpAt = client?.Player?.HealthPct ?? -1;
		}

		private void ClearEmergencySpellBans()
		{
			var now = DateTime.UtcNow;
			string[] keys = { "shadow_bolt", "fear", "cow", "life_tap" };
			foreach (var k in keys)
			{
				if (spellFailureTrackers.TryGetValue(k, out var t) && t.BannedUntilUtc > now)
				{
					t.BannedUntilUtc = now;
					t.FailStreak = 0;
				}
			}
		}

		/// <summary>DoT: каст + опциональная Lua-проверка ауры (aura) на цели — меньше ложных success в learning.</summary>
		private bool TryCastScoredWithDotDebuffCheck(string actionKey, int slot, GameObject target, params string[] spellNames)
		{
			if (IsSpellTemporarilyBanned(actionKey) || target == null)
			{
				return false;
			}

			bool casted = TryCastByNameOrSlotVerified(slot, null, 90, null, spellNames);
			bool ok = casted;
			if (casted && _warlockMl != null && _warlockMl.VerifyDotCastsWithLua && client?.Player != null)
			{
				int ms = _warlockMl.VerifyDotCastDelayMs;
				if (ms > 0)
				{
					Thread.Sleep(CapCombatDelayMs(ms));
				}

				var owner = client.Player;
				var names = spellNames != null
					? spellNames.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray()
					: Array.Empty<string>();
				ok = names.Length > 0 && HasAnyAura(target, owner, names);
			}

			RecordSpellCastResult(actionKey, ok);
			return ok;
		}

		private bool IsSpellTemporarilyBanned(string actionKey)
		{
			if (string.IsNullOrWhiteSpace(actionKey))
			{
				return false;
			}

			return spellFailureTrackers.TryGetValue(actionKey, out var tracker)
				&& tracker.BannedUntilUtc > DateTime.UtcNow;
		}

		private void RecordSpellCastResult(string actionKey, bool success)
		{
			if (string.IsNullOrWhiteSpace(actionKey))
			{
				return;
			}

			if (!spellFailureTrackers.TryGetValue(actionKey, out var tracker))
			{
				tracker = new SpellFailureTracker();
				spellFailureTrackers[actionKey] = tracker;
			}

			tracker.Attempts++;
			_warlockLearning.RecordCastLearningFromAttempt(success);
			if (success)
			{
				tracker.FailStreak = 0;
				return;
			}

			tracker.Fails++;
			tracker.FailStreak++;
			if (tracker.FailStreak >= 3)
			{
				double t = Math.Min(1.0, tracker.FailStreak / 6.0);
				var banForRaw = TimeSpan.FromMilliseconds(
					SpellFailureBanMin.TotalMilliseconds +
					(SpellFailureBanMax.TotalMilliseconds - SpellFailureBanMin.TotalMilliseconds) * t);
				var banFor = CapCombatDelay(banForRaw);
				tracker.BannedUntilUtc = DateTime.UtcNow + banFor;
				tracker.FailStreak = 0;
				ThrottledDecisionLog($"spell-ban-{actionKey}", $"spell anti-stuck: ban {actionKey} for {banFor.TotalSeconds:F1}s");
			}
		}

		private bool TryCastByNameOrSlot(int actionSlot, params string[] spellNames)
		{
			return TryCastByNameOrSlotVerified(actionSlot, null, 90, null, spellNames);
		}

		private bool TryCastByNameOrSlotVerified(int actionSlot, GameObject target, int settleDelayMs, string[] expectedAuras, params string[] spellNames)
		{
			int gcdBefore = ReadGlobalCooldownRemainingMs();
			if (TryCastAny(spellNames))
			{
				return ConfirmCastAccepted(target, gcdBefore, settleDelayMs, expectedAuras);
			}

			// Fallback (резерв): жмём конкретный слот action bar (панели действий),
			// если каст по имени не сработал из-за локали/ранга/особенностей клиента.
			if (!TryUseActionSlot(actionSlot))
			{
				return false;
			}

			return ConfirmCastAccepted(target, gcdBefore, settleDelayMs, expectedAuras);
		}

		private int ReadGlobalCooldownRemainingMs()
		{
			return ParseLuaInt(
				client.ExecLuaAndGetResult(
					"local s,d,e=GetSpellCooldown(61304); local rem=0; if e==1 and d and d>0 and s and s>0 then rem=math.max(0,(s+d-GetTime())*1000) end; sf_gcdVerify=math.floor(rem+0.5)",
					"sf_gcdVerify"),
				0);
		}

		private bool ConfirmCastAccepted(GameObject target, int gcdBeforeMs, int settleDelayMs, string[] expectedAuras)
		{
			if (client?.Player == null)
			{
				return false;
			}

			int budgetMs = CapCombatDelayMs(Math.Max(20, settleDelayMs));
			DateTime deadlineUtc = DateTime.UtcNow + TimeSpan.FromMilliseconds(budgetMs);
			const int sliceMs = 18;

			while (DateTime.UtcNow < deadlineUtc)
			{
				if (client.Player.IsCastingOrChanneling())
				{
					return true;
				}

				if (target != null && expectedAuras != null && expectedAuras.Length > 0
					&& HasAnyAura(target, client.Player, expectedAuras))
				{
					return true;
				}

				int gcdAfterMs = ReadGlobalCooldownRemainingMs();
				if (gcdAfterMs >= 220 && (gcdBeforeMs <= 90 || gcdAfterMs > gcdBeforeMs + 80))
				{
					return true;
				}

				Thread.Sleep(sliceMs);
			}

			int gcdFinal = ReadGlobalCooldownRemainingMs();
			return gcdFinal >= 220 && (gcdBeforeMs <= 90 || gcdFinal > gcdBeforeMs + 80);
		}

		private bool TryUseActionSlot(int actionSlot)
		{
			if (actionSlot <= 0)
			{
				return false;
			}

			try
			{
				int usable = ParseLuaInt(
					client.ExecLuaAndGetResult(
						$"sf_slotUsable = IsUsableAction({actionSlot}) and 1 or 0",
						"sf_slotUsable"),
					0);
				if (usable == 0)
				{
					return false;
				}

				int cooldownActive = ParseLuaInt(
					client.ExecLuaAndGetResult(
						$"local s,d,e=GetActionCooldown({actionSlot}); sf_slotCd=((e==1 and d and d>0 and s and s>0) and 1 or 0)",
						"sf_slotCd"),
					0);
				if (cooldownActive == 1)
				{
					return false;
				}

				client.ExecLua($"UseAction({actionSlot})");
				return true;
			}
			catch
			{
				return false;
			}
		}

		private bool HasAnyAura(GameObject target, GameObject owner, params string[] auraNames)
		{
			if (target == null || auraNames == null)
			{
				return false;
			}

			foreach (var aura in auraNames)
			{
				if (string.IsNullOrWhiteSpace(aura))
				{
					continue;
				}

				if (client.HasAura(target, aura, owner))
				{
					return true;
				}
			}

			return false;
		}

		private bool TryCastAny(params string[] spellNames)
		{
			if (spellNames == null)
			{
				return false;
			}

			foreach (var spell in spellNames)
			{
				if (string.IsNullOrWhiteSpace(spell))
				{
					continue;
				}

				if (client.IsOnCooldown(spell))
				{
					continue;
				}

				if (!client.CanBeCasted(spell))
				{
					continue;
				}

				client.CastSpell(spell);
				return true;
			}

			return false;
		}

		private void TryLogWarlockPlayerLoadoutIfDue()
		{
			if (!CombatEventsJsonl.IsReady || !IsWarlockProfile() || client?.Player == null)
			{
				return;
			}

			var now = DateTime.UtcNow;
			int level = ParseLuaInt(client.ExecLuaAndGetResult("sf_pvl=(UnitLevel('player') or 0); sf_pvl", "sf_pvl"), 0);
			bool firstEver = _lastPlayerLoadoutLoggedAt == DateTime.MinValue;
			bool interval = !firstEver && now - _lastPlayerLoadoutLoggedAt >= PlayerLoadoutLogInterval;
			bool levelChanged = _lastLoadoutPlayerLevel != int.MinValue && level != _lastLoadoutPlayerLevel;
			if (!firstEver && !interval && !levelChanged)
			{
				return;
			}

			_lastPlayerLoadoutLoggedAt = now;
			_lastLoadoutPlayerLevel = level;
			CombatEventsPlayerLoadout.TryLogWarlock(client, _warlockMl, () => _runtimeTactics.GetActiveTacticsVersionLabel());
		}

	}
}
