using System;
using System.Collections.Generic;
using System.Linq;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Смерть, воскрешение, ghost run и взаимодействие с трупом.
	/// </summary>
	internal sealed partial class NearestTargetInteractWork
	{

		private void UpdateResurrectionState()
		{
			if (client?.Player == null)
			{
				return;
			}

			if (client.Player.Health > 0)
			{
				lastAlivePosition = client.Player.Coordinates;
			}

			bool isDeadOrGhost = client.Player.Health <= 0
				|| ParseLuaInt(client.ExecLuaAndGetResult("sf_isDeadOrGhost = UnitIsDeadOrGhost('player') and 1 or 0", "sf_isDeadOrGhost"), 0) == 1;
			if (isDeadOrGhost && !wasPlayerDeadOrGhost)
			{
				lastDeathPosition = lastAlivePosition.Distance(Vector3.Zero) > 0.001f
					? lastAlivePosition
					: client.Player.Coordinates;
				deathPositionCaptured = true;
				_navigation.ResetCorpseRunPathingState();
				SafeDebugLog($"corpse-run: death position captured x={lastDeathPosition.x:F1}, y={lastDeathPosition.y:F1}, z={lastDeathPosition.z:F1}");
				if (!deathOutcomeLoggedForCurrentLife)
				{
					RegisterCombatOutcome(false, "death", _targeting.LearningLastTargetEntryId);
					deathOutcomeLoggedForCurrentLife = true;
				}
			}

			if (!isDeadOrGhost && wasPlayerDeadOrGhost)
			{
				// После воскрешения разрешаем один ранний бафф, затем снова 29 минут до следующего.
				warlockLastDemonSkinAt = DateTime.MinValue;
				warlockDemonSkinMissingSince = DateTime.MinValue;
				deathPositionCaptured = false;
				lastDeathPosition = Vector3.Zero;
				_navigation.ResetCorpseRunPathingState();
				SafeDebugLog("warlock: resurrection detected, Demon Skin timer reset");
				deathOutcomeLoggedForCurrentLife = false;
				if (IsWarlockProfile() && _warlockMl != null)
				{
					warlockPostResPetRoutinePending = true;
					warlockPostResNeedsDemonSkin = true;
					SafeDebugLog("warlock: post-resurrect voidwalker + pet defensive scheduled");
				}
			}

			wasPlayerDeadOrGhost = isDeadOrGhost;
		}

		/// <summary>После воскрешения: Summon Voidwalker, затем PetDefensiveMode (защита). true — дождаться каста, остальной тик не выполняем.</summary>
		private bool TryProcessPostResurrectionVoidwalkerRoutine()
		{
			if (client?.Player == null)
			{
				return false;
			}

			if (client.Player.IsCastingOrChanneling())
			{
				return true;
			}

			if (warlockPostResNeedsDemonSkin
				&& TryCastScored("demon_skin", _warlockMl.SlotDemonSkin, "Demon Skin", "Шкура демона"))
			{
				warlockLastDemonSkinAt = DateTime.UtcNow;
				warlockDemonSkinMissingSince = DateTime.MinValue;
				warlockPostResNeedsDemonSkin = false;
				SafeDebugLog("warlock: post-resurrect — Demon Skin applied");
				return true;
			}

			if (HasWarlockActivePet())
			{
				if (_warlockMl != null && _warlockMl.PetDefensiveModeAfterResurrect)
				{
					TryWarlockPetDefensiveMode();
				}
				warlockPostResPetRoutinePending = warlockPostResNeedsDemonSkin;
				SafeDebugLog("warlock: post-resurrect питомец на месте, PetDefensiveMode + buff check");
				return false;
			}

			// В бою обычно нельзя призывать демона. Если Skin не применился (слот/GCD/мана),
			// нельзя возвращать true при warlockPostResNeedsDemonSkin — иначе весь Tick() глотается
			// и бот никогда не дойдёт до ротации/атаки.
			if (client.Player.IsInCombat())
			{
				warlockPostResPetRoutinePending = false;
				warlockPostResNeedsDemonSkin = false;
				return false;
			}

			if (_warlockMl == null)
			{
				return false;
			}

			if (!_warlockMl.SummonVoidwalkerAfterResurrect)
			{
				warlockPostResPetRoutinePending = warlockPostResNeedsDemonSkin;
				return false;
			}

			bool started = TryCastByNameOrSlot(
				_warlockMl.SlotSummonVoidwalker,
				"Summon Voidwalker",
				"Summon Void Walker",
				"Призыв демона Бездны",
				"Призыв демона бездны");
			if (started)
			{
				SafeDebugLog("warlock: post-resurrect — Summon Voidwalker (старт каста)");
				return true;
			}
			// Не удалось начать призыв: не теряем флаг, повторим на следующем тике.
			warlockPostResPetRoutinePending = true;
			return false;
		}

		private bool HasWarlockActivePet()
		{
			if (client?.Player == null)
			{
				return false;
			}
			return ParseLuaInt(
				client.ExecLuaAndGetResult(
					"sf_pet=UnitExists('pet') and (not UnitIsDead('pet')) and 1 or 0",
					"sf_pet"),
				0) == 1;
		}

		/// <summary>Режим питомца «задняя»/defensive (как кнопка на панели питомца в WoW).</summary>
		private void TryWarlockPetDefensiveMode()
		{
			if (client == null)
			{
				return;
			}
			try
			{
				client.ExecLua("if UnitExists('pet') and (not UnitIsDead('pet')) and PetDefensiveMode then PetDefensiveMode() end");
			}
			catch
			{
			}
		}

		private void UpdateLearningTargetSnapshot(GameObject currentTarget)
		{
			if (currentTarget == null)
			{
				return;
			}

			_targeting.RecordLearningSnapshot(currentTarget);
			_warlockLearning.RefreshCombatLearningModeForTarget(_targeting.LearningLastTargetEntryId);
		}

		private void TryRegisterKillOutcomeFromInvalidTarget(GameObject currentTarget)
		{
			if (_targeting.LearningLastTargetGuid == 0)
			{
				return;
			}

			bool sameTargetContext = currentTarget == null || currentTarget.GUID == _targeting.LearningLastTargetGuid || _targeting.CurrentTargetGuid == _targeting.LearningLastTargetGuid;
			if (!sameTargetContext)
			{
				return;
			}

			if (_targeting.LearningLastTargetHealth <= 0)
			{
				RegisterCombatOutcome(true, "kill", _targeting.LearningLastTargetEntryId);
				_targeting.ClearLearningSnapshot();
			}
		}

		private bool HandleDeathAndCorpseRecovery()
		{
			if (client?.Player == null || client.ObjectManager == null)
			{
				return false;
			}

			bool isDead = client.Player.Health <= 0;
			bool isGhost = ParseLuaInt(
				client.ExecLuaAndGetResult("sf_isGhost = UnitIsGhost('player') and 1 or 0", "sf_isGhost"),
				0) == 1;
			bool isDeadOrGhost = isDead
				|| ParseLuaInt(client.ExecLuaAndGetResult("sf_isDeadOrGhost = UnitIsDeadOrGhost('player') and 1 or 0", "sf_isDeadOrGhost"), 0) == 1;
			if (!isDeadOrGhost)
			{
				corpseRepopAttemptsThisDeath = 0;
				return false;
			}
			combatState = CombatState.CorpseRun;

			ResetTargetState();

			// Фаза 1: release spirit (освобождение духа), если персонаж ещё не призрак.
			if (!isGhost)
			{
				if (corpseRepopAttemptsThisDeath < 8
					&& DateTime.UtcNow - lastCorpseReleaseAttemptAt >= CorpseReleaseAttemptInterval)
				{
					lastCorpseReleaseAttemptAt = DateTime.UtcNow;
					corpseRepopAttemptsThisDeath++;
					client.ExecLua("RepopMe()");
					SafeDebugLog($"corpse-run: RepopMe() attempt={corpseRepopAttemptsThisDeath}");
				}
				return true;
			}

			corpseRepopAttemptsThisDeath = 0;

			// Фаза 2: ghost run (бег к трупу).
			var myCorpse = FindNearestCorpseObject();
			if (myCorpse != null)
			{
				float corpseDistance = client.Player.GetDistance(myCorpse);
				if (corpseDistance <= CorpseRetrieveDistance)
				{
					TryAcceptCorpseResurrectPopup();
					if (DateTime.UtcNow - lastCorpseRetrieveAttemptAt >= CorpseRetrieveAttemptInterval)
					{
						lastCorpseRetrieveAttemptAt = DateTime.UtcNow;
						client.ExecLua("RetrieveCorpse()");
						SafeDebugLog($"corpse-run: RetrieveCorpse(), dist={corpseDistance:F1}");
					}
					return true;
				}

				_navigation.NavigateCorpseRunGoal(myCorpse.Coordinates, $"corpse-run: navigate to corpse, dist={corpseDistance:F1}");
				SafeDebugLog($"corpse-run: navigate to corpse, dist={corpseDistance:F1}");
				return true;
			}

			// Fallback 1: если объект трупа не найден (стриминг/дальность), идём в запомненную точку смерти.
			if (deathPositionCaptured && lastDeathPosition.Distance(Vector3.Zero) > 0.001f)
			{
				float deathPointDistance = client.Player.Coordinates.Distance(lastDeathPosition);
				if (deathPointDistance <= CorpseRetrieveDistance)
				{
					TryAcceptCorpseResurrectPopup();
					if (DateTime.UtcNow - lastCorpseRetrieveAttemptAt >= CorpseRetrieveAttemptInterval)
					{
						lastCorpseRetrieveAttemptAt = DateTime.UtcNow;
						client.ExecLua("RetrieveCorpse()");
						SafeDebugLog($"corpse-run: near death point, probing RetrieveCorpse(), dist={deathPointDistance:F1}");
					}
					return true;
				}

				if (deathPointDistance > CorpseRetrieveDistance)
				{
					_navigation.NavigateCorpseRunGoal(lastDeathPosition, $"corpse-run: navigate to death point, dist={deathPointDistance:F1}");
					SafeDebugLog($"corpse-run: corpse object not found, navigate to death point, dist={deathPointDistance:F1}");
					return true;
				}
			}

			// Fallback 2: периодически пробуем RetrieveCorpse().
			TryAcceptCorpseResurrectPopup();
			if (DateTime.UtcNow - lastCorpseRetrieveAttemptAt >= TimeSpan.FromSeconds(2.5))
			{
				lastCorpseRetrieveAttemptAt = DateTime.UtcNow;
				client.ExecLua("RetrieveCorpse()");
				SafeDebugLog("corpse-run: corpse object not found, probing RetrieveCorpse()");
			}
			return true;
		}

		private void TryAcceptCorpseResurrectPopup()
		{
			var now = DateTime.UtcNow;
			if (lastCorpseUiAcceptAttemptAt != DateTime.MinValue
				&& now - lastCorpseUiAcceptAttemptAt < CorpseUiAcceptAttemptInterval)
			{
				return;
			}

			lastCorpseUiAcceptAttemptAt = now;
			client.ExecLua(@"
if StaticPopup1 and StaticPopup1:IsVisible() and StaticPopup1Button1 and StaticPopup1Button1:IsVisible() then
  StaticPopup1Button1:Click();
end
if StaticPopup2 and StaticPopup2:IsVisible() and StaticPopup2Button1 and StaticPopup2Button1:IsVisible() then
  StaticPopup2Button1:Click();
end");
			SafeDebugLog("corpse-run: try accept resurrect popup");
		}

		private GameObject FindNearestCorpseObject()
		{
			if (client?.Player == null || client.ObjectManager == null)
			{
				return null;
			}

			var me = client.Player.Coordinates;
			var deathAnchor = deathPositionCaptured ? lastDeathPosition : me;
			return client.ObjectManager
				.Where(obj => obj != null)
				.Where(obj => obj.Type == GameObjectType.Corpse)
				// Игнорируем "левые" трупы с другой зоны/карты: ориентируемся на точку смерти.
				.Where(obj => obj.Coordinates.Distance(deathAnchor) <= 120f)
				.OrderBy(obj => me.Distance(obj.Coordinates))
				.FirstOrDefault();
		}
	}
}
