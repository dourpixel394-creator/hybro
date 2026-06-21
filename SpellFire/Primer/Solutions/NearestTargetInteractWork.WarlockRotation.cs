using System;
using System.Collections.Generic;
using System.Linq;
using SpellFire.Primer.Solutions.WarlockServices;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Основной тик ротации варлока (scored actions, касты, fallbacks).
	/// Хуки бандита (снимок контекста, запись шага, бонусы к очкам) пока остаются на том же partial-классе без отдельных колбэков; вынос бандита — следующая фаза после квестов.
	/// </summary>
	internal sealed partial class NearestTargetInteractWork
	{
		private bool TryExecuteWarlockRotation(GameObject target)
		{
			if (target == null || client == null || client.Player == null)
			{
				return false;
			}

			GameObject playerGo = client.Player;
			ThrottledEnsureTargetSelected(target);
			Vector3 targetFacePos = target.Coordinates;
			FaceTarget(target, true, targetFacePos);

			float banditDistance = playerGo.GetDistance(target);
			BuildBanditSnapshot(target, banditDistance, out var banditContextKey, out var banditFeatures);

			var now = DateTime.UtcNow;
			_warlockDots.CleanupCaches(now);
			LogWarlockRotationSnapshot(target, now);
			UpdateFightTracking(target);

			string tacticsDot = _runtimeTactics.GetEffectiveDotPolicy("safe", target);
			var tacticsRotation = _runtimeTactics.GetEffectiveRotation(target);

			// 1) Pre-combat: Demon Skin только когда баффа НЕТ.
			// Добавляем короткое окно подтверждения отсутствия баффа, чтобы не реагировать на единичный "глюк" чтения ауры.
			bool canRefreshBuff = now - warlockLastDemonSkinAt >= WarlockBuffRecastCooldown;
			bool preCombatState = !playerGo.IsInCombat();
			bool safeToBuff = playerGo.HealthPct > 70 && playerGo.ManaPct > 30;
			bool hasDemonSkin = HasAnyAura(playerGo, playerGo, "Demon Skin", "Шкура демона");
			if (hasDemonSkin)
			{
				warlockDemonSkinMissingSince = DateTime.MinValue;
			}
			else if (warlockDemonSkinMissingSince == DateTime.MinValue)
			{
				warlockDemonSkinMissingSince = now;
			}

			bool buffMissingConfirmed = !hasDemonSkin
				&& warlockDemonSkinMissingSince != DateTime.MinValue
				&& now - warlockDemonSkinMissingSince >= TimeSpan.FromSeconds(2);
			if (canRefreshBuff && preCombatState && safeToBuff && buffMissingConfirmed)
			{
				if (TryCastScored("demon_skin", _warlockMl.SlotDemonSkin, "Demon Skin", "Шкура демона"))
				{
					RecordBanditLearningStep("demon_skin", banditContextKey, banditFeatures);
					warlockLastDemonSkinAt = now;
					warlockDemonSkinMissingSince = DateTime.MinValue;
					SetWarlockLastAction("demon_skin", "precombat_buff");
					return true;
				}
			}

			bool shortTtkTarget = IsLikelyShortTtkTarget(target);
			if (TryApplyWarlockMultiTargetDots(target, now, shortTtkTarget, tacticsDot))
			{
				return true;
			}

			bool targetThreatensPlayer = WarlockTargetingService.IsThreatToPlayer(target, playerGo.GUID);
			bool targetThreatensPet = WarlockTargetingService.IsThreatToPet(target, playerGo);
			float noKiteMelee = (float)_warlockMl.NoKiteMeleeDistance;
			bool meleePressureNow = targetThreatensPlayer && banditDistance <= noKiteMelee + 1.8f;
			double sinceFightStartMs = _warlockLearning.ActiveFightStartedAt == DateTime.MinValue
				? Double.MaxValue
				: (DateTime.UtcNow - _warlockLearning.ActiveFightStartedAt).TotalMilliseconds;
			double meleePressureWindowMs = 6500;
			switch (tacticsDot)
			{
				case "safe":
					meleePressureWindowMs = 8500;
					break;
				case "aggressive":
					meleePressureWindowMs = 4500;
					break;
				case "none":
					meleePressureWindowMs = 4000;
					break;
			}

			bool earlyMeleePressureWindow = meleePressureNow && sinceFightStartMs <= meleePressureWindowMs;
			float engageSlack = tacticsDot == "safe" ? 1.0f : (tacticsDot == "aggressive" ? 3.0f : 2.0f);
			bool fastDotSafeWindow = tacticsDot != "none"
				&& !targetThreatensPlayer
				&& !earlyMeleePressureWindow
				&& combatState != CombatState.Emergency
				&& banditDistance <= _resolvedRangedEngageDistance + engageSlack;
			int fearHpThreshold;
			int cowHpThreshold;
			double defensivePressure;
			GetAdaptiveWarlockDefensiveThresholds(target, out fearHpThreshold, out cowHpThreshold, out defensivePressure, tacticsDot);
			ThrottledDecisionLog(
				"warlock-defensive-thresholds",
				$"warlock defensive thresholds: fear<={fearHpThreshold}, cow<={cowHpThreshold}, pressure={defensivePressure:F2}, entry={(int)target.EntryID}",
				TimeSpan.FromSeconds(3));
			var scoredActions = new List<ScoredAction>();
			_warlockLearning.TargetLearningByEntry.TryGetValue((int)target.EntryID, out var targetStatsForScore);
			var scoreBundle = WarlockActionScoreEvaluator.Build(
				new WarlockScoreBuildInput(
					shortTtkTarget,
					targetStatsForScore,
					target,
					now,
					combatState,
					_warlockLearning.CombatLearningMode,
					_warlockMl,
					_warlockDots,
					client,
					() => CountNearbyHostileUnits(18f),
					(t, o, auraNames) => HasAnyAura(t, o, auraNames)));
			ThrottledDecisionLog(
				"warlock-action-scores",
				$"warlock action scores: fear={scoreBundle.Fear} cow={scoreBundle.Cow} life_tap={scoreBundle.LifeTap} coa={scoreBundle.Coa} corruption={scoreBundle.Corruption} immolate={scoreBundle.Immolate} shadow_bolt={scoreBundle.ShadowBolt} | state={combatState.ToString().ToLowerInvariant()} mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()} shortTtk={(shortTtkTarget ? 1 : 0)} entry={(int)target.EntryID}",
				TimeSpan.FromSeconds(2.5));

			// Fast DoT opener: порядок как в tactics.rotation (только coa/corruption).
			if (fastDotSafeWindow && !shortTtkTarget
				&& TryWarlockFastDotOpenerFromTactics(
					target,
					now,
					banditContextKey,
					banditFeatures,
					tacticsRotation))
			{
				return true;
			}

			if (targetThreatensPlayer && playerGo.HealthPct > 0 && playerGo.HealthPct <= fearHpThreshold)
			{
				scoredActions.Add(ScoredAction.Cast("fear", scoreBundle.Fear, _warlockMl.SlotFear, "Fear", "Страх", "low_hp_safety"));
			}
			else if (earlyMeleePressureWindow)
			{
				// В первые секунды под мили-pressure не тратим GCD на DoT-opener.
				scoredActions.Add(ScoredAction.Cast("fear", scoreBundle.Fear + 26, _warlockMl.SlotFear, "Fear", "Страх", "melee_pressure_open"));
			}

			if (targetThreatensPlayer
				&& playerGo.HealthPct > 0 && playerGo.HealthPct <= cowHpThreshold
				&& !HasAnyAura(target, playerGo, "Curse of Agony", "Проклятие агонии")
				&& !HasAnyAura(target, playerGo, "Curse of Weakness", "Проклятие слабости"))
			{
				scoredActions.Add(ScoredAction.Cast("cow", scoreBundle.Cow, _warlockMl.SlotCow, "Curse of Weakness", "Проклятие слабости", "defensive_curse"));
			}
			else if (!targetThreatensPlayer && targetThreatensPet)
			{
				// Второй приоритет после self-defense: защита демона без Fear.
				scoredActions.Add(ScoredAction.Cast("cow", scoreBundle.Cow + 20, _warlockMl.SlotCow, "Curse of Weakness", "Проклятие слабости", "protect_pet"));
				scoredActions.Add(ScoredAction.Cast("shadow_bolt", scoreBundle.ShadowBolt + 26, _warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы", "protect_pet_nuke"));
			}

			bool canLifeTap = now - warlockLastLifeTapAt >= WarlockLifeTapCooldown;
			int lifeTapManaThreshold = _warlockLearning.CombatLearningMode == CombatLearningMode.Aggressive ? 24 : (_warlockLearning.CombatLearningMode == CombatLearningMode.Safe ? 14 : 18);
			int lifeTapHealthThreshold = _warlockLearning.CombatLearningMode == CombatLearningMode.Safe ? 78 : (_warlockLearning.CombatLearningMode == CombatLearningMode.Aggressive ? 56 : 65);
			if (tacticsDot == "safe")
			{
				lifeTapManaThreshold -= 3;
				lifeTapHealthThreshold = Math.Min(92, lifeTapHealthThreshold + 4);
			}
			else if (tacticsDot == "aggressive")
			{
				lifeTapManaThreshold += 4;
				lifeTapHealthThreshold = Math.Max(35, lifeTapHealthThreshold - 5);
			}
			else if (tacticsDot == "none")
			{
				lifeTapManaThreshold += 2;
			}

			lifeTapManaThreshold = Math.Max(5, Math.Min(88, lifeTapManaThreshold));
			lifeTapHealthThreshold = Math.Max(32, Math.Min(92, lifeTapHealthThreshold));
			if (canLifeTap && playerGo.ManaPct >= 0 && playerGo.ManaPct < lifeTapManaThreshold && playerGo.HealthPct > lifeTapHealthThreshold)
			{
				scoredActions.Add(ScoredAction.Cast("life_tap", scoreBundle.LifeTap, _warlockMl.SlotLifeTap, "Life Tap", "Жизнеотвод", "mana_recovery"));
			}

			if (shortTtkTarget)
			{
				ThrottledDecisionLog(
					"warlock-ttk-short",
					$"warlock rotation: short ttk target={target.GUID}, hpPct={target.HealthPct}, choose direct damage");
			}
			else
			{
				ThrottledDecisionLog(
					"warlock-ttk-long",
					$"warlock rotation: long ttk target={target.GUID}, hpPct={target.HealthPct}, choose full dots");
			}

			if (tacticsDot != "none"
				&& !earlyMeleePressureWindow
				&& !shortTtkTarget
				&& WarlockRotationDotTracker.CanRecast(_warlockDots.LastCoaAtByTarget, target.GUID, now)
				&& !HasAnyAura(target, playerGo, "Curse of Agony", "Проклятие агонии"))
			{
				scoredActions.Add(ScoredAction.Cast("coa", scoreBundle.Coa, _warlockMl.SlotCoa, "Curse of Agony", "Проклятие агонии", "dot_open"));
			}

			if (tacticsDot != "none"
				&& !earlyMeleePressureWindow
				&& !shortTtkTarget
				&& WarlockRotationDotTracker.CanRecast(_warlockDots.LastCorruptionAtByTarget, target.GUID, now)
				&& !HasAnyAura(target, playerGo, "Corruption", "Порча"))
			{
				scoredActions.Add(ScoredAction.Cast("corruption", scoreBundle.Corruption, _warlockMl.SlotCorruption, "Corruption", "Порча", "dot_core"));
			}

			int immolateHpThreshold = _warlockLearning.CombatLearningMode == CombatLearningMode.Aggressive ? 32 : (_warlockLearning.CombatLearningMode == CombatLearningMode.Safe ? 52 : 40);
			if (tacticsDot == "safe")
			{
				immolateHpThreshold += 10;
			}
			else if (tacticsDot == "aggressive")
			{
				immolateHpThreshold = Math.Max(18, immolateHpThreshold - 10);
			}

			bool targetLikelyLivesLong = tacticsDot != "none" && target.HealthPct > immolateHpThreshold && !shortTtkTarget;
			bool enoughManaForImmolate = playerGo.ManaPct > 28;
			if (!earlyMeleePressureWindow
				&& targetLikelyLivesLong
				&& enoughManaForImmolate
				&& WarlockRotationDotTracker.CanRecast(_warlockDots.LastImmolateAtByTarget, target.GUID, now)
				&& !HasAnyAura(target, playerGo, "Immolate", "Жертвенный огонь"))
			{
				scoredActions.Add(ScoredAction.Cast("immolate", scoreBundle.Immolate, _warlockMl.SlotImmolate, "Immolate", "Жертвенный огонь", "dot_long_ttk"));
			}
			else if (!targetLikelyLivesLong)
			{
				ThrottledDecisionLog("warlock-skip-immolate-ttk", $"warlock skip: Immolate target={target.GUID}, reason=short_ttk");
			}

			scoredActions.Add(ScoredAction.Cast("shadow_bolt", scoreBundle.ShadowBolt, _warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы", shortTtkTarget ? "direct_short_ttk" : "filler"));

			// Макро-экшены выживания: бандит может выбрать не только одиночный спелл, но и связку.
			if (combatState == CombatState.Emergency && !targetThreatensPet)
			{
				bool allowPanicDisengage = ShouldEnablePanicDisengageForTarget(target);
				int panicScore = scoreBundle.Fear + 14;
				int fearLosScore = scoreBundle.Fear + 10;
				int cowKiteScore = scoreBundle.Cow + 7;
				if (allowPanicDisengage)
				{
					scoredActions.Add(ScoredAction.Cast("panic_disengage", panicScore, _warlockMl.SlotFear, "Fear", "Страх", "macro_emergency_disengage"));
				}
				scoredActions.Add(ScoredAction.Cast("fear_then_los", fearLosScore, _warlockMl.SlotFear, "Fear", "Страх", "macro_fear_los"));
				scoredActions.Add(ScoredAction.Cast("cow_then_kite", cowKiteScore, _warlockMl.SlotCow, "Curse of Weakness", "Проклятие слабости", "macro_cow_kite"));
			}
			else if (earlyMeleePressureWindow)
			{
				// До первого надёжного ответа в мили не кайтим, а форсируем контроль/урон.
				scoredActions.Add(ScoredAction.Cast("shadow_bolt", scoreBundle.ShadowBolt + 34, _warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы", "melee_pressure_nuke"));
				scoredActions.Add(ScoredAction.Cast("cow", scoreBundle.Cow + 14, _warlockMl.SlotCow, "Curse of Weakness", "Проклятие слабости", "melee_pressure_defensive_curse"));
				ClearEmergencySpellBans();
			}

			ApplyBanditBonusesToScoredActions(scoredActions, banditContextKey, banditFeatures);
			var orderedActions = OrderWarlockScoredActionsByTactics(scoredActions, tacticsRotation);
			var blockersByAction = new Dictionary<string, ActionAttemptBlockers>(StringComparer.OrdinalIgnoreCase);
			foreach (var action in orderedActions)
			{
				float actionDistance = playerGo.GetDistance(target);
				blockersByAction[action.Key] = CaptureCombatActionBlockers(action.Key, target, actionDistance);
			}
			LogWarlockDecisionTraceStart(target, orderedActions, blockersByAction);
			var failedActions = new List<string>();

			foreach (var action in orderedActions)
			{
				float actionDistance = playerGo.GetDistance(target);
				var blockers = CaptureCombatActionBlockers(action.Key, target, actionDistance);
				bool casted;
				if (action.Key == "coa" || action.Key == "corruption" || action.Key == "immolate")
				{
					// params string[] — передаём только массив имён (en/ru), без дублирования литералами+массивом
					casted = TryCastScoredWithDotDebuffCheck(
						action.Key, action.Slot, target, action.SpellNames ?? Array.Empty<string>());
				}
				else if (action.Key == "panic_disengage")
				{
					casted = TryMacroPanicDisengage(target, actionDistance);
				}
				else if (action.Key == "fear_then_los")
				{
					casted = TryMacroFearThenLos(target, actionDistance);
				}
				else if (action.Key == "cow_then_kite")
				{
					casted = TryMacroCowThenKite(target, actionDistance);
				}
				else
				{
					casted = TryCastScored(action.Key, action.Slot, action.SpellNames);
				}

				if (!casted)
				{
					string failReason = ResolveActionAttemptFailureReason(action.Key, blockers);
					LogActionAttemptTiming(action.Key, false, failReason, target, actionDistance, blockers);
					failedActions.Add($"{action.Key}:{failReason}");
					bool emergencyMacroFailedUnknown =
						combatState == CombatState.Emergency
						&& failReason == "cast_failed_unknown"
						&& (action.Key == "panic_disengage" || action.Key == "fear_then_los" || action.Key == "cow_then_kite");
					if (emergencyMacroFailedUnknown)
					{
						var nowFail = DateTime.UtcNow;
						bool sameTarget = warlockUnknownFailTargetGuid == target.GUID;
						bool withinWindow = warlockUnknownEmergencyMacroFailAt != DateTime.MinValue
							&& (nowFail - warlockUnknownEmergencyMacroFailAt).TotalSeconds <= 10;
						if (sameTarget && withinWindow)
						{
							warlockUnknownEmergencyMacroFailStreak++;
						}
						else
						{
							warlockUnknownFailTargetGuid = target.GUID;
							warlockUnknownEmergencyMacroFailStreak = 1;
						}
						warlockUnknownEmergencyMacroFailAt = nowFail;

						if (warlockUnknownEmergencyMacroFailStreak >= 3)
						{
							warlockUnknownEmergencyMacroFailStreak = 0;
							warlockUnknownFailTargetGuid = 0;
							bool moved = _navigation.TryRepositionForTargetLos(target, "emergency_macro_unknown_fail");
							if (!moved)
							{
								_navigation.ThrottledNavigate(target.Coordinates);
							}
							SafeDebugLog($"emergency macro failover: target={target.GUID}, action={action.Key}, reason={failReason}, fallback={(moved ? "los_reposition" : "navigate_target")}");
							LogWarlockDecisionTraceResult(
								target,
								moved ? "los_reposition" : "navigate_target",
								"emergency_macro_failover",
								-1,
								"forced_recovery_after_unknown_fail",
								string.Join("|", failedActions.Take(6)));
							SetWarlockLastAction(moved ? "los_reposition" : "navigate_target", "emergency_macro_failover");
							return true;
						}
					}
					ThrottledDecisionLog($"warlock-skip-{action.Key}", $"warlock skip: {action.Key} target={target.GUID}, cast failed");
					continue;
				}

				RecordBanditLearningStep(action.Key, banditContextKey, banditFeatures);

				if (action.Key == "life_tap")
				{
					warlockLastLifeTapAt = now;
				}
				else if (action.Key == "coa")
				{
					_warlockDots.LastCoaAtByTarget[target.GUID] = now;
				}
				else if (action.Key == "corruption")
				{
					_warlockDots.LastCorruptionAtByTarget[target.GUID] = now;
				}
				else if (action.Key == "immolate")
				{
					_warlockDots.LastImmolateAtByTarget[target.GUID] = now;
				}

				ThrottledDecisionLog($"warlock-cast-{action.Key}", $"warlock cast: {action.Key} target={target.GUID}, score={action.Score}");
				LogActionAttemptTiming(action.Key, true, "cast_success", target, actionDistance, blockers);
				warlockUnknownEmergencyMacroFailStreak = 0;
				warlockUnknownFailTargetGuid = 0;
				LogWarlockDecisionTraceResult(
					target,
					action.Key,
					action.Reason,
					action.Score,
					"cast_success",
					failedActions.Count > 0 ? string.Join("|", failedActions.Take(6)) : "none");
				SetWarlockLastAction(action.Key, action.Reason);
				return true;
			}

			// Fallback (резерв): если все score-кандидаты не скастовались, пробуем минимум урона,
			// чтобы не зависать в состоянии no_cast_available.
			if (TryCastScored("shadow_bolt", _warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы"))
			{
				RecordBanditLearningStep("shadow_bolt", banditContextKey, banditFeatures);
				ThrottledDecisionLog("warlock-fallback-sb", $"warlock fallback cast: shadow_bolt target={target.GUID}");
				LogActionAttemptTiming("shadow_bolt", true, "fallback_cast_success", target, playerGo.GetDistance(target), CaptureCombatActionBlockers("shadow_bolt", target, playerGo.GetDistance(target)));
				LogWarlockDecisionTraceResult(
					target,
					"shadow_bolt",
					"fallback_no_cast",
					-1,
					"fallback_cast_success",
					failedActions.Count > 0 ? string.Join("|", failedActions.Take(6)) : "none");
				SetWarlockLastAction("shadow_bolt", "fallback_no_cast");
				return true;
			}

			// Последний fallback: старт автоатаки слотом Attack, если касты недоступны.
			if (TryUseActionSlot(_warlockMl.SlotAttack))
			{
				ThrottledDecisionLog("warlock-fallback-attack", $"warlock fallback action: attack slot target={target.GUID}");
				LogActionAttemptTiming("attack", true, "fallback_attack_success", target, playerGo.GetDistance(target), CaptureCombatActionBlockers("attack", target, playerGo.GetDistance(target)));
				LogWarlockDecisionTraceResult(
					target,
					"attack",
					"fallback_no_cast",
					-1,
					"fallback_attack_success",
					failedActions.Count > 0 ? string.Join("|", failedActions.Take(6)) : "none");
				SetWarlockLastAction("attack", "fallback_no_cast");
				return true;
			}

			// LoS recovery (восстановление линии видимости): если цель за препятствием,
			// смещаемся боком вместо спама кастов/атаки в дерево/стену.
			if (_navigation.TryRepositionForTargetLos(target, "rotation_no_cast"))
			{
				LogWarlockDecisionTraceResult(
					target,
					"los_reposition",
					"los_blocked",
					-1,
					"fallback_los_reposition",
					failedActions.Count > 0 ? string.Join("|", failedActions.Take(6)) : "none");
				SetWarlockLastAction("los_reposition", "los_blocked");
				return true;
			}

			LogWarlockDecisionTraceResult(
				target,
				"none",
				"no_cast_available",
				-1,
				"all_failed",
				failedActions.Count > 0 ? string.Join("|", failedActions.Take(6)) : "none");
			SetWarlockLastAction("none", "no_cast_available");
			if (combatState == CombatState.Emergency)
			{
				ClearEmergencySpellBans();
			}
			LearningTelemetry.Log("no_cast_available", o =>
			{
				o["target"] = target.GUID;
				o["entry"] = (int)target.EntryID;
				o["dist"] = playerGo.GetDistance(target);
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
				o["meleeTimeSec"] = _warlockLearning.BanditFightMeleeSeconds;
				o["emergencySec"] = _warlockLearning.BanditFightEmergencySeconds;
			});
			LogDelayBreakdown(
				"no_cast_available",
				target.GUID,
				(int)target.EntryID,
				_warlockLearning.ActiveFightStartedAt == DateTime.MinValue ? -1 : (DateTime.UtcNow - _warlockLearning.ActiveFightStartedAt).TotalMilliseconds);
			return false;
		}

		/// <summary>Первые GCD DoT в порядке <paramref name="rotation"/> (corruption / coa).</summary>
		private bool TryWarlockFastDotOpenerFromTactics(
			GameObject target,
			DateTime now,
			string banditContextKey,
			double[] banditFeatures,
			IReadOnlyList<string> rotation)
		{
			if (target == null || rotation == null || rotation.Count == 0 || client?.Player == null)
			{
				return false;
			}

			GameObject openerPlayer = client.Player;
			foreach (var label in rotation)
			{
				switch (NormalizeRotationActionKey(label))
				{
					case "corruption":
						if (WarlockRotationDotTracker.CanRecast(_warlockDots.LastCorruptionAtByTarget, target.GUID, now)
							&& !HasAnyAura(target, openerPlayer, "Corruption", "Порча")
							&& TryCastScoredWithDotDebuffCheck("corruption", _warlockMl.SlotCorruption, target, "Corruption", "Порча"))
						{
							_warlockDots.LastCorruptionAtByTarget[target.GUID] = now;
							RecordBanditLearningStep("corruption", banditContextKey, banditFeatures);
							ThrottledDecisionLog("warlock-fast-dot-corruption", $"warlock fast DoT opener: corruption target={target.GUID}");
							SetWarlockLastAction("corruption", "fast_dot_open");
							return true;
						}

						break;
					case "coa":
						if (WarlockRotationDotTracker.CanRecast(_warlockDots.LastCoaAtByTarget, target.GUID, now)
							&& !HasAnyAura(target, openerPlayer, "Curse of Agony", "Проклятие агонии")
							&& TryCastScoredWithDotDebuffCheck("coa", _warlockMl.SlotCoa, target, "Curse of Agony", "Проклятие агонии"))
						{
							_warlockDots.LastCoaAtByTarget[target.GUID] = now;
							RecordBanditLearningStep("coa", banditContextKey, banditFeatures);
							ThrottledDecisionLog("warlock-fast-dot-coa", $"warlock fast DoT opener: coa target={target.GUID}");
							SetWarlockLastAction("coa", "fast_dot_open");
							return true;
						}

						break;
				}
			}

			return false;
		}

		private List<ScoredAction> OrderWarlockScoredActionsByTactics(List<ScoredAction> scoredActions, IReadOnlyList<string> rotation)
		{
			bool useRotation = rotation != null && rotation.Count > 0;
			return scoredActions
				.OrderBy(a => GetWarlockActionPriorityGroup(a))
				.ThenBy(a => useRotation ? GetRotationSortIndex(a.Key, rotation) : 0)
				.ThenByDescending(a => a.Score)
				.ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
				.ThenBy(a => a.Reason ?? string.Empty, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		private static int GetWarlockActionPriorityGroup(ScoredAction a)
		{
			if (a == null)
			{
				return 9;
			}

			switch (a.Key)
			{
				case "panic_disengage":
				case "fear_then_los":
				case "cow_then_kite":
					return 0;
				case "life_tap":
					return 1;
				default:
					var reason = a.Reason ?? string.Empty;
					if (reason.IndexOf("melee_pressure", StringComparison.OrdinalIgnoreCase) >= 0
						|| reason.IndexOf("protect_pet", StringComparison.OrdinalIgnoreCase) >= 0
						|| reason.IndexOf("defensive", StringComparison.OrdinalIgnoreCase) >= 0
						|| reason.IndexOf("low_hp", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						return 1;
					}

					if (a.Key == "fear" || a.Key == "cow")
					{
						return 1;
					}

					return 2;
			}
		}

		private static int GetRotationSortIndex(string actionKey, IReadOnlyList<string> rotation)
		{
			string nk = NormalizeRotationActionKey(actionKey);
			for (int i = 0; i < rotation.Count; i++)
			{
				if (string.Equals(NormalizeRotationActionKey(rotation[i]), nk, StringComparison.OrdinalIgnoreCase))
				{
					return i;
				}
			}

			return 400 + (Math.Abs((actionKey ?? string.Empty).GetHashCode()) % 400);
		}

		private static string NormalizeRotationActionKey(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
			{
				return string.Empty;
			}

			var s = raw.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
			switch (s)
			{
				case "sb":
				case "shadowbolt":
				case "shadow_bolt":
				case "стрела_тьмы":
					return "shadow_bolt";
				case "coa":
				case "curse_of_agony":
				case "cursed_agony":
					return "coa";
				case "cow":
				case "curse_of_weakness":
				case "cow_weakness":
					return "cow";
				case "corr":
				case "corruption":
					return "corruption";
				case "immo":
				case "immolate":
					return "immolate";
				case "life_tap":
				case "lifetap":
					return "life_tap";
				case "fear":
					return "fear";
				default:
					return s;
			}
		}
	}
}
