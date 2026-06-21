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
	internal sealed partial class NearestTargetInteractWork
	{
		private readonly Client client;
		/// <summary>Пороги TTK и слоты панели для бандита/CD-фич (global.warlockCombatLearning в config.json).</summary>
		private readonly WarlockCombatLearningConfig _warlockMl;
		/// <summary>Каталог логов (logs/ или logs/subdir/ для A/B).</summary>
		private readonly string _logsDirectory;
		/// <summary>Вся ML-логика варлока (бандит, per-entry stats, датасет/модель).</summary>
		private readonly WarlockLearningService _warlockLearning;
		/// <summary>Опасные касты: база + extra из config.</summary>
		private readonly HashSet<int> dangerousCastSpellIdsMerged;
		/// <summary>Throttling смены цели в пачке (target nearest).</summary>
		private DateTime lastPackRetabAt = DateTime.MinValue;
		private DateTime lastAntiAfkPulseAt = DateTime.MinValue;
		private static readonly TimeSpan AntiAfkPulseInterval = TimeSpan.FromSeconds(45);

		private const float BaseTargetDistance = 80f;
		private const float EngageDistance = 5f;
		private const float DisengageDistance = 7f;
		private const float CorpseRetrieveDistance = 32f;
		private static readonly TimeSpan CorpseRetrieveAttemptInterval = TimeSpan.FromSeconds(1.2);
		private static readonly TimeSpan CorpseReleaseAttemptInterval = TimeSpan.FromSeconds(2.35);
		private static readonly TimeSpan CorpseUiAcceptAttemptInterval = TimeSpan.FromMilliseconds(900);
		// Demon Skin: не чаще одного раза в 29 минут.
		private static readonly TimeSpan WarlockBuffRecastCooldown = TimeSpan.FromMinutes(29);
		private static readonly TimeSpan WarlockLifeTapCooldown = TimeSpan.FromSeconds(3.5);
		private DateTime warlockLastDemonSkinAt = DateTime.MinValue;
		private DateTime warlockDemonSkinMissingSince = DateTime.MinValue;
		/// <summary>После воскрешения: призыв Voidwalker + PetDefensiveMode (режим питомца «защита»).</summary>
		private bool warlockPostResPetRoutinePending = false;
		private bool warlockPostResNeedsDemonSkin = false;
		private bool wasPlayerDeadOrGhost = false;
		private DateTime warlockLastLifeTapAt = DateTime.MinValue;
		private readonly WarlockRotationDotTracker _warlockDots = new WarlockRotationDotTracker();
		private readonly Dictionary<string, DateTime> decisionLogThrottleUntil = new Dictionary<string, DateTime>();
		private DateTime lastWarlockSnapshotAt = DateTime.MinValue;
		private static readonly TimeSpan WarlockSnapshotInterval = TimeSpan.FromSeconds(2);
		private string warlockLastAction = "none";
		private string warlockLastActionReason = "init";
		private DateTime warlockLastActionAt = DateTime.MinValue;
		private DateTime warlockLastFearAt = DateTime.MinValue;
		private int warlockFearCastHpAt = -1;
		private DateTime warlockLastFearLosMacroAt = DateTime.MinValue;
		private long warlockLastFearLosMacroTargetGuid;
		private int warlockFearLosMacroChainCount;
		private static readonly TimeSpan WarlockFearLosMacroBaseCooldown = TimeSpan.FromSeconds(4);
		private DateTime warlockLastPanicDisengageAt = DateTime.MinValue;
		private long warlockLastPanicDisengageTargetGuid;
		private int warlockPanicDisengageChainCount;
		private int warlockPanicDisengageNoEffectStreak;
		private static readonly TimeSpan WarlockPanicDisengageBaseCooldown = TimeSpan.FromSeconds(6);
		private DateTime warlockLastKiteAt = DateTime.MinValue;
		private static readonly TimeSpan WarlockKiteInterval = TimeSpan.FromMilliseconds(1200);
		private DateTime warlockLastCasterMicroStepAt = DateTime.MinValue;
		private static readonly TimeSpan WarlockCasterMicroStepInterval = TimeSpan.FromMilliseconds(900);
		private DateTime idleWatchStartedAt = DateTime.MinValue;
		private DateTime idleWatchLastLogAt = DateTime.MinValue;
		private Vector3 idleWatchAnchorPos = Vector3.Zero;
		private static readonly TimeSpan IdleWatchDetectAfter = TimeSpan.FromSeconds(15);
		private static readonly TimeSpan IdleWatchLogInterval = TimeSpan.FromSeconds(8);
		private long warlockUnknownFailTargetGuid;
		private int warlockUnknownEmergencyMacroFailStreak;
		private DateTime warlockUnknownEmergencyMacroFailAt = DateTime.MinValue;
		private DateTime lastCorpseRetrieveAttemptAt = DateTime.MinValue;
		private DateTime lastCorpseReleaseAttemptAt = DateTime.MinValue;
		private int corpseRepopAttemptsThisDeath;
		private DateTime lastCorpseUiAcceptAttemptAt = DateTime.MinValue;
		private Vector3 lastAlivePosition = Vector3.Zero;
		private Vector3 lastDeathPosition = Vector3.Zero;
		private bool deathPositionCaptured = false;
		private CombatState combatState = CombatState.Search;
		private CombatState lastCombatState = CombatState.Search;
		private DateTime combatStateSince = DateTime.MinValue;
		private bool deathOutcomeLoggedForCurrentLife = false;
		/// <summary>Лог-пролог боя (до первого действия бота) и отметка первого действия в бою.</summary>
		private bool activeFightPreludeLogged = false;
		private bool activeFightFirstActionLogged = false;
		private DateTime lastCombatActionAttemptAt = DateTime.MinValue;
		/// <summary>Базовый whitelist id опасных кастов (3.3.5); к нему мержатся <see cref="WarlockCombatLearningConfig.ExtraDangerousCastSpellIds"/>.</summary>
		private static readonly int[] DefaultDangerousCastSpellIds =
		{
			11639, 11640, 12471, 15230, 15238, 15654, 19816, 20545, 22419, 25035, 25645, 26047, 33066, 36127, 36279
		};

		private readonly Dictionary<string, SpellFailureTracker> spellFailureTrackers = new Dictionary<string, SpellFailureTracker>();
		private static readonly TimeSpan SpellFailureBanMin = TimeSpan.FromSeconds(2);
		private static readonly TimeSpan SpellFailureBanMax = TimeSpan.FromSeconds(4);
		/// <summary>Порог HP/маны: ниже 35% не начинаем новый бой (но текущий не бросаем).</summary>
		private const int LowResourcePctThreshold = 35;

		private bool interactionStarted = false;
		private bool attackStarted = false;
		private bool action2Pressed = false;
		private DateTime lastAttackAttemptAt = DateTime.MinValue;
		private static readonly TimeSpan AttackRetryInterval = TimeSpan.FromMilliseconds(1800);
		private static readonly TimeSpan InteractInterval = TimeSpan.FromMilliseconds(350);
		private TimeSpan nextFaceInterval = TimeSpan.FromMilliseconds(320);
		private int inRangeStableTicks = 0;
		private const int StableTicksToEngage = 2;
		private bool inEngageMode = false;
		private static readonly TimeSpan EngageAttackDelay = TimeSpan.FromMilliseconds(150);
		private DateTime enteredEngageAt = DateTime.MinValue;
		private const float DeadZoneAngleDegrees = 8f;
		private const float MaxTurnStepDegrees = 14f;
		private const float AimJitterDegrees = 2.5f;
		private static readonly TimeSpan AttackValidationWindow = TimeSpan.FromSeconds(2.5);
		private static readonly TimeSpan AttackValidationStationaryTime = TimeSpan.FromMilliseconds(450);
		private readonly ActionScheduler scheduler = new ActionScheduler();
		private readonly WarlockNavigationService _navigation;
		private readonly WarlockTargetingService _targeting;
		private int attackBaselineHealth = -1;
		private DateTime attackValidationDeadline = DateTime.MinValue;
		private DateTime stationarySince = DateTime.MinValue;
		private bool attackValidated = false;
		private int attackValidationFailures = 0;
		private const int AttackValidationMissesBeforeBlacklist = 3;
		private const int PanicDisengageLossStreakThreshold = 2;
		private static readonly TimeSpan CombatStallCheckInterval = TimeSpan.FromMilliseconds(800);
		private static readonly TimeSpan CombatStallMaxWithoutProgress = TimeSpan.FromSeconds(2.2);
		private DateTime lastCombatStallCheckAt = DateTime.MinValue;
		private DateTime lastCombatProgressAt = DateTime.UtcNow;
		private DateTime lastRetargetAttemptAt = DateTime.MinValue;
		private static readonly TimeSpan RetargetAttemptInterval = TimeSpan.FromMilliseconds(1200);
		private readonly object logLock = new object();
		private readonly string debugLogPath;
		/// <summary>Последняя ошибка записи основного combat-movement.log (диагностика, если файл не появляется).</summary>
		internal static string LastPrimaryDebugLogError { get; private set; }
		private readonly RuntimeTacticsStore _runtimeTactics;
		/// <summary>Последние дистанции из тактик/config для ranged-профиля (используются в подборе macro/страха).</summary>
		private float _resolvedRangedEngageDistance;
		private float _resolvedRangedDisengageDistance;
		private DateTime _lastCombatEventsTickAt = DateTime.MinValue;
		private static readonly TimeSpan CombatEventsTickInterval = TimeSpan.FromSeconds(2);
		private long _combatEventsPrevTargetGuid;
		private long _combatEventsCombatStartEmittedGuid;
		private DateTime _lastCombatEventNoCastLoggedAt = DateTime.MinValue;
		private DateTime _lastPlayerLoadoutLoggedAt = DateTime.MinValue;
		private int _lastLoadoutPlayerLevel = int.MinValue;
		private static readonly TimeSpan PlayerLoadoutLogInterval = TimeSpan.FromMinutes(30);
		/// <summary>CLEU SPELL_CAST_FAILED (LoS) — окно, в котором считаем цель «за преградой».</summary>
		private static readonly TimeSpan SpellCastFailedLosWindow = TimeSpan.FromSeconds(2.8);
		private bool warlockActionBarResolveDone;
		/// <summary>Дистанция шага при критическом отступлении от пачки (BuildRetreatPoint).</summary>
		private const float CriticalRetreatDistance = 14f;
		private const int CombatActionMaxDelayMs = 100;

		public NearestTargetInteractWork(Client client)
		{
			this.client = client;
			_warlockMl = WarlockCombatLearningConfig.CreateSanitized(SFConfig.Global?.WarlockCombatLearning)
				?? WarlockCombatLearningConfig.CreateSanitized(null);
			dangerousCastSpellIdsMerged = new HashSet<int>(DefaultDangerousCastSpellIds);
			if (_warlockMl.ExtraDangerousCastSpellIds != null)
			{
				foreach (var id in _warlockMl.ExtraDangerousCastSpellIds)
				{
					dangerousCastSpellIdsMerged.Add(id);
				}
			}

			_logsDirectory = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs"));
			if (!string.IsNullOrEmpty(_warlockMl.CombatLogSubdirectory))
			{
				_logsDirectory = Path.GetFullPath(Path.Combine(_logsDirectory, _warlockMl.CombatLogSubdirectory));
			}

			Directory.CreateDirectory(_logsDirectory);
			debugLogPath = Path.GetFullPath(Path.Combine(_logsDirectory, "combat-movement.log"));
			_runtimeTactics = new RuntimeTacticsStore(AppDomain.CurrentDomain.BaseDirectory, SafeDebugLog);
			string combatDatasetPath = Path.Combine(_logsDirectory, "combat_dataset.jsonl");
			string combatModelPath = Path.Combine(_logsDirectory, "combat_model.json");
			string combatBanditPath = Path.Combine(_logsDirectory, "combat_bandit.json");
			Action clearFightPreludeFlags = () =>
			{
				activeFightPreludeLogged = false;
				activeFightFirstActionLogged = false;
			};
			Action resetFightUiOnNewFight = () =>
			{
				activeFightPreludeLogged = false;
				activeFightFirstActionLogged = false;
				lastCombatActionAttemptAt = DateTime.MinValue;
			};
			_warlockLearning = new WarlockLearningService(
				_warlockMl,
				combatDatasetPath,
				combatModelPath,
				combatBanditPath,
				SafeDebugLog,
				clearFightPreludeFlags,
				resetFightUiOnNewFight);
			var builtNav = WarlockNavigationService.BuildNavClient(SafeDebugLog);
			var navCallbacks = new WarlockNavigationCallbacks(
				ThrottledEnsureTargetSelected,
				IsCurrentTargetLineOfSightBlocked,
				LogNavigationLosRecovery,
				ResetTargetState,
				() => ParseLuaInt(client.ExecLuaAndGetResult("sf_playerLevel = UnitLevel('player') or 1", "sf_playerLevel"), 1));
			_navigation = new WarlockNavigationService(
				client,
				builtNav,
				scheduler,
				navCallbacks,
				SafeDebugLog,
				CapCombatDelay,
				IsCombatActionTimingStrict);
			var targetingCallbacks = new WarlockTargetingCallbacks(
				SafeDebugLog,
				IsAttackable,
				BuildRetreatPoint,
				() => _warlockLearning.MarkBanditFightUsedPanic(),
				ResetTargetState,
				ParseLuaInt);
			_targeting = new WarlockTargetingService(client, _navigation, _warlockLearning.TargetLearningByEntry, dangerousCastSpellIdsMerged, targetingCallbacks);
			_warlockLearning.AttachTargeting(_targeting.IsHopelessTargetByLearning, _targeting.IsBanditDangerousEnemyCast);
			// auto-start: раньше сервер поднимался только при первом ThrottledNavigate — ярлык на Primer.exe не запускал nav.
			if (builtNav != null && SFConfig.Global != null && SFConfig.Global.NavServerAutoStart)
			{
				try
				{
					if (builtNav.EnsureConnected())
					{
						SafeDebugLog("nav: preflight ok (auto-start + TCP, см. config navServerExePath / navServerHost)");
					}
					else
					{
						SafeDebugLog("nav: preflight: TCP не поднялся — проверь, что AmeisenNavigationServer слушает порт, путь exe и mmaps.");
					}
				}
				catch (Exception ex)
				{
					SafeDebugLog($"nav: preflight error: {ex.Message}");
				}
			}
			LearningTelemetry.Init(AppDomain.CurrentDomain.BaseDirectory, _warlockMl.CombatLogSubdirectory);
			CombatEventsJsonl.Init(AppDomain.CurrentDomain.BaseDirectory);
			if (!CombatEventsJsonl.IsReady)
			{
				SafeDebugLog($"combat_events jsonl: disabled ({CombatEventsJsonl.LastInitError ?? "unknown"})");
			}

			CombatEventsCombatLogBridge.TryRegister(client, () => _runtimeTactics.GetActiveTacticsVersionLabel());
			CombatSpellLosBridge.TryRegister(client);
			_resolvedRangedEngageDistance = (float)_warlockMl.RangedEngageDistance;
			_resolvedRangedDisengageDistance = (float)_warlockMl.RangedDisengageDistance;
			if (!LearningTelemetry.IsReady)
			{
				SafeDebugLog($"learning telemetry: disabled ({LearningTelemetry.LastInitError ?? "unknown"})");
			}
			SafeDebugLog(
				$"warlock ml: slots lifeTap={_warlockMl.SlotLifeTap}, fear={_warlockMl.SlotFear}, void={_warlockMl.SlotSummonVoidwalker}, offensive=[{string.Join(",", _warlockMl.OffensiveSlots)}], ttkShort<={_warlockMl.TtkShortSec:F1}s; contextual bandit + dataset only for Warlock + this solution (see config info).");
			_warlockLearning.InitializeOnStartup();
			LearningTelemetry.Log("state_after_load", o =>
			{
				o["combatModelTargetTypes"] = _warlockLearning.TargetLearningByEntry.Count;
				o["recentOutcomesQueue"] = _warlockLearning.RecentCombatOutcomesQueueSize;
				o["banditTableContexts"] = _warlockLearning.CountTableContexts();
				o["banditLinearActions"] = _warlockLearning.CountLinearActions();
			});
			SafeDebugLog($"solution initialized, bandit contexts={_warlockLearning.CountTableContexts()} linear={_warlockLearning.CountLinearActions()}");
			string combatJsonlPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "combat", "combat_events.jsonl"));
			string launcherDbg = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-debug.log"));
			SafeDebugLog($"log paths: movement={debugLogPath} | combat_events={combatJsonlPath} | launcher={launcherDbg}");
		}

		internal void Tick()
		{
			try
			{
				_runtimeTactics.RefreshIfDue();

				if (!client.GetObjectMgrAndPlayer())
				{
					ResetTargetState();
					return;
				}

				TryLogWarlockPlayerLoadoutIfDue();

				if (client.Player == null || client.ObjectManager == null || client.ControlInterface == null)
				{
					ResetTargetState();
					return;
				}

				if (!warlockActionBarResolveDone && IsWarlockProfile())
				{
					warlockActionBarResolveDone = true;
					WarlockActionBarSlotResolver.TryApply(client, _warlockMl, SafeDebugLog);
				}

				UpdateResurrectionState();
				if (HandleDeathAndCorpseRecovery())
				{
					return;
				}

				// Мёртвый/призрак без сработавшего corpse-run (нет OM и т.п.) — не крутим бой.
				bool deadOrGhostHard = client.Player.Health <= 0
					|| ParseLuaInt(client.ExecLuaAndGetResult("sf_deadOrGhostHard = UnitIsDeadOrGhost('player') and 1 or 0", "sf_deadOrGhostHard"), 0) == 1;
				if (deadOrGhostHard)
				{
					ThrottledDecisionLog(
						"hard-dead-guard",
						"tick hard-guard: dead/ghost but corpse-run did not handle (check ObjectManager / Lua)",
						TimeSpan.FromSeconds(2));
					ResetTargetState();
					return;
				}

				TrySendAntiAfkPulse();

				// Warlock: после смерти/воскрешения — призыв демона Бездны (Voidwalker) и «защита» питомцу.
				if (warlockPostResPetRoutinePending
					&& _warlockMl != null
					&& IsWarlockProfile()
					&& TryProcessPostResurrectionVoidwalkerRoutine())
				{
					return;
				}

				if (_targeting.HandleCriticalHostileSituation())
				{
					return;
				}

				// Не начинаем атаку/поиск цели при низком HP или мане; уже идущий бой не прерываем.
				if (IsResourceTooLowForNewCombat() && !IsCommittedToCurrentEngagement())
				{
					ThrottledDecisionLog(
						"pause-low-resource",
						$"tick pause: low resources hp={client.Player.HealthPct}, mana={client.Player.ManaPct}, committed=0",
						TimeSpan.FromSeconds(2));
					try
					{
						client.ControlInterface.remoteControl.CGPlayer_C__ClickToMoveStop(client.Player.GetAddress());
					}
					catch
					{
						// Не роняем цикл из-за stop movement.
					}

					ResetTargetState();
					return;
				}

				var currentTarget = GetCurrentTargetObject();
				TryLogIdleWatchdog(currentTarget);
				UpdateLearningTargetSnapshot(currentTarget);
				if (!IsTargetValid(currentTarget))
				{
					TryRegisterKillOutcomeFromInvalidTarget(currentTarget);
					ResetTargetState();
					currentTarget = FindNearestTarget();
					if (currentTarget == null)
					{
						_navigation.HandleNoTargetAvailable();
						return;
					}

					_targeting.CurrentTargetGuid = currentTarget.GUID;
					ResetAdaptiveTargetSearch();
					PrimeAttackValidation(currentTarget);
					ThrottledEnsureTargetSelected(currentTarget);
				}

				if (_targeting.CurrentTargetGuid == 0)
				{
					var nearestTarget = FindNearestTarget();
					if (nearestTarget == null)
					{
						_navigation.HandleNoTargetAvailable();
						return;
					}

					_targeting.CurrentTargetGuid = nearestTarget.GUID;
					currentTarget = nearestTarget;
					ResetAdaptiveTargetSearch();
					PrimeAttackValidation(currentTarget);
					ThrottledEnsureTargetSelected(currentTarget);
				}

				currentTarget = PromoteImmediateThreatTarget(currentTarget);
				UpdateLearningTargetSnapshot(currentTarget);
				if (!IsTargetValid(currentTarget))
				{
					TryRegisterKillOutcomeFromInvalidTarget(currentTarget);
					ResetTargetState();
					return;
				}

				bool isRangedProfile = IsRangedCombatProfile();
				float engageDistance;
				float disengageDistance;
				if (isRangedProfile)
				{
					_runtimeTactics.GetRangedDistances(
						(float)_warlockMl.RangedEngageDistance,
						(float)_warlockMl.RangedDisengageDistance,
						currentTarget,
						out engageDistance,
						out disengageDistance);
					_resolvedRangedEngageDistance = engageDistance;
					_resolvedRangedDisengageDistance = disengageDistance;
				}
				else
				{
					engageDistance = EngageDistance;
					disengageDistance = DisengageDistance;
					_resolvedRangedEngageDistance = (float)_warlockMl.RangedEngageDistance;
					_resolvedRangedDisengageDistance = (float)_warlockMl.RangedDisengageDistance;
				}

				float distance = client.Player.GetDistance(currentTarget);
				Vector3 tickTargetPosition = currentTarget.Coordinates;
				bool rangedSpellInRange = !isRangedProfile || IsCurrentTargetInPrimaryRangedCastRange();
				int maxHostilesBeforeRetreat = _runtimeTactics.GetMaxHostilesBeforeRetreatOrDefault(3);
				combatState = DetermineCombatState(currentTarget, distance, engageDistance, maxHostilesBeforeRetreat);
				LogCombatStateTransition(currentTarget, distance);
				TryLogCombatEvents(currentTarget, distance);
				UpdateCombatProgressStamp(currentTarget, distance);
				// Ranged: накапливаем «стабильно в бою» по реальному рейнджу заклинания и внешней границе гистерезиса
				// (disengage), иначе можно застрять между engage и disengage: SB уже в рейндже, а distance > engage
				// — inRangeStableTicks никогда не дойдёт до StableTicksToEngage и ротация не запустится.
				bool inStableCombatBand = rangedSpellInRange
					&& (isRangedProfile ? distance <= disengageDistance : distance <= engageDistance);
				if (inStableCombatBand)
				{
					if (!inEngageMode)
					{
						enteredEngageAt = DateTime.UtcNow;
					}

					inEngageMode = true;
					inRangeStableTicks++;
				}
				else if (distance > disengageDistance)
				{
					inEngageMode = false;
					inRangeStableTicks = 0;
				}
				else if (isRangedProfile && distance <= engageDistance && !rangedSpellInRange)
				{
					// Для ranged-профиля держим преследование, пока цель не в реальном range основного каста.
					inEngageMode = false;
					inRangeStableTicks = 0;
				}
				else if (isRangedProfile && !inEngageMode)
				{
					// Для ranged-классов не бежим в мили, если цель уже в допустимом радиусе каста.
					inEngageMode = true;
					inRangeStableTicks = Math.Max(inRangeStableTicks, 1);
					if (enteredEngageAt == DateTime.MinValue)
					{
						enteredEngageAt = DateTime.UtcNow;
					}
				}

				if (!inEngageMode)
				{
					// Держим цель выбранной уже на подходе, чтобы не терять таргет перед боем.
					ThrottledEnsureTargetSelected(currentTarget);
					if (_navigation.ProcessApproachPhaseNavigation(currentTarget, distance, tickTargetPosition))
					{
						return;
					}
				}

				if (isRangedProfile && !IsCurrentTargetInPrimaryRangedCastRange())
				{
					inEngageMode = false;
					inRangeStableTicks = 0;
					_navigation.ThrottledNavigate(tickTargetPosition);
					return;
				}

				// Цель достигнута, сбрасываем проверку застревания и detour.
				_navigation.ClearDetour();

				if (TryRecoverFromCombatStall(currentTarget, distance))
				{
					return;
				}

				if (inRangeStableTicks < StableTicksToEngage)
				{
					return;
				}

				if (DateTime.UtcNow - enteredEngageAt < CapCombatDelay(EngageAttackDelay))
				{
					return;
				}

				bool isWarlockProfile = IsWarlockProfile();
				if (isWarlockProfile)
				{
					TryWarlockPackRetargetThrottled(currentTarget);
				}

				if (isWarlockProfile && TryHandleWarlockDangerousCast(currentTarget, distance))
				{
					return;
				}

				// Превентивный anti-kite шаг против кастеров у границы ренжа/LoS, чтобы держать «про-позицию».
				if (isWarlockProfile && TryHandleWarlockCasterMicroStep(currentTarget, distance))
				{
					return;
				}

				if (isWarlockProfile && TryHandleWarlockRealisticKite(currentTarget, distance))
				{
					return;
				}

				if (!interactionStarted)
				{
					ThrottledEnsureTargetSelected(currentTarget);
					client.ControlInterface.remoteControl.CGPlayer_C__ClickToMoveStop(client.Player.GetAddress());
					interactionStarted = true;
				}

				if (!attackStarted)
				{
					ThrottledEnsureTargetSelected(currentTarget);
					FaceTarget(currentTarget, true, tickTargetPosition);

					if (!isRangedProfile && client.Player.TargetGUID == currentTarget.GUID && !client.Player.IsAutoAttacking())
					{
						client.CastSpell("Attack");
					}

					attackStarted = true;
				}

				if (isWarlockProfile)
				{
					// Для Warlock ротация должна крутиться постоянно, а не один раз за бой.
					// Иначе после первого удачного self-buff (например, Demon Skin) бот может "замолчать".
					bool casted = TryExecuteWarlockRotation(currentTarget);
					if (!casted)
					{
						// Fallback (резервный путь): если именованные спеллы не прошли (локаль/ранг/бар),
						// жмём action slot 2 как раньше.
						PressAction2(currentTarget);
					}
					action2Pressed = true;
				}
				else if (!action2Pressed)
				{
					PressAction2(currentTarget);
					action2Pressed = true;
				}

				// Во время каста/чаннела не дёргаем повторные команды атаки.
				bool isCastingOrChanneling = client.Player.IsCastingOrChanneling();
				if (isCastingOrChanneling)
				{
					UpdateAttackValidation(currentTarget);
					return;
				}

				bool targetLost = client.Player.TargetGUID != currentTarget.GUID;
				bool attackStopped = !client.Player.IsAutoAttacking();
				bool shouldRetryAttack = targetLost || attackStopped;

				if (shouldRetryAttack && DateTime.UtcNow - lastAttackAttemptAt >= CapCombatDelay(AttackRetryInterval))
				{
					if (!CanRunThrottled("attack-retry", AttackRetryInterval, 120))
					{
						UpdateAttackValidation(currentTarget);
						return;
					}

					ThrottledEnsureTargetSelected(currentTarget);
					client.ControlInterface.remoteControl.CGPlayer_C__ClickToMoveStop(client.Player.GetAddress());
					FaceTarget(currentTarget, true, tickTargetPosition);
					if (!isRangedProfile)
					{
						client.CastSpell("Attack");
					}
					if (isWarlockProfile)
					{
						TryExecuteWarlockRotation(currentTarget);
					}
					else
					{
						client.ExecLua($"UseAction({_warlockMl.SlotAttack})");
					}
					lastAttackAttemptAt = DateTime.UtcNow;
					attackStarted = true;
					action2Pressed = true;
				}

				UpdateAttackValidation(currentTarget);
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[NearestTargetInteractWork] Tick error: {ex.Message}");
				SafeDebugLog($"tick error: {ex.Message}");
				ResetTargetState();
			}
			finally
			{
				// Максимально агрессивно по GCD: мало спим, но КАЖДЫЙ тик — своё число мс (base + Uniform[0, jitter]).
				int baseTickMs = Math.Max(1, _warlockMl.SolutionTickDelayMs);
				int jitterCap = Math.Max(0, _warlockMl.SolutionTickJitterMaxMs);
				int sleepMs = jitterCap == 0
					? baseTickMs
					: baseTickMs + SFUtil.RandomGenerator.Next(0, jitterCap + 1);
				sleepMs = CapCombatDelayMs(sleepMs);
				Thread.Sleep(sleepMs);
			}
		}

		private void LogFightPrelude(GameObject target)
		{
			if (activeFightPreludeLogged || target == null || client?.Player == null || client.ObjectManager == null)
			{
				return;
			}

			long playerGuid = client.Player.GUID;
			float distance = client.Player.GetDistance(target);
			int hostiles18 = _targeting.CountNearbyHostileUnits(18f);
			int dangerScore = _targeting.ComputeTargetDangerPriority(new TargetCandidate
			{
				Object = target,
				Distance = distance,
				IsThreatToPlayer = WarlockTargetingService.IsThreatToPlayer(target, playerGuid)
			});

			var attackers = client.ObjectManager
				.Where(obj => obj != null)
				.Where(obj => obj.Type == GameObjectType.Unit)
				.Where(obj => obj.Health > 0)
				.Where(IsAttackable)
				.Where(obj => client.Player.GetDistance(obj) <= 18f)
				.Where(obj => obj.TargetGUID == playerGuid)
				.Select(obj => $"{(int)obj.EntryID}:{obj.GUID}")
				.Take(4)
				.ToArray();
			string attackersSummary = attackers.Length == 0 ? "none" : string.Join(",", attackers);

			SafeDebugLog(
				$"fight prelude: target={target.GUID}, entry={(int)target.EntryID}, dist={distance:F1}, hp={client.Player.HealthPct}, mana={client.Player.ManaPct}, hostiles18={hostiles18}, attackers={attackersSummary}, dangerScore={dangerScore}, state={combatState.ToString().ToLowerInvariant()}, mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()}");
			LearningTelemetry.Log("fight_prelude", o =>
			{
				o["target"] = target.GUID;
				o["entry"] = (int)target.EntryID;
				o["dist"] = Math.Round(distance, 2);
				o["hp"] = client.Player.HealthPct;
				o["mana"] = client.Player.ManaPct;
				o["hostiles18"] = hostiles18;
				o["attackers"] = attackersSummary;
				o["dangerScore"] = dangerScore;
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
			});

			activeFightPreludeLogged = true;
		}

		private void TryLogFightFirstAction(string action, string reason, DateTime now)
		{
			if (activeFightFirstActionLogged || _warlockLearning.ActiveFightTargetGuid == 0 || _warlockLearning.ActiveFightStartedAt == DateTime.MinValue)
			{
				return;
			}

			if (string.IsNullOrWhiteSpace(action)
				|| string.Equals(action, "none", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(reason, "precombat_buff", StringComparison.OrdinalIgnoreCase))
			{
				return;
			}

			double sinceFightStartMs = Math.Max(0, (now - _warlockLearning.ActiveFightStartedAt).TotalMilliseconds);
			if (sinceFightStartMs >= 1200)
			{
				LogDelayBreakdown("first_action_delay", _warlockLearning.ActiveFightTargetGuid, _warlockLearning.ActiveFightTargetEntry, sinceFightStartMs);
			}
			SafeDebugLog(
				$"fight first action: target={_warlockLearning.ActiveFightTargetGuid}, entry={_warlockLearning.ActiveFightTargetEntry}, action={action}, why={reason}, sinceFightStartMs={sinceFightStartMs:F0}, hp={client?.Player?.HealthPct ?? -1}, mana={client?.Player?.ManaPct ?? -1}");
			LearningTelemetry.Log("fight_first_action", o =>
			{
				o["target"] = _warlockLearning.ActiveFightTargetGuid;
				o["entry"] = _warlockLearning.ActiveFightTargetEntry;
				o["action"] = action;
				o["why"] = reason;
				o["sinceFightStartMs"] = Math.Round(sinceFightStartMs, 0);
				o["hp"] = client?.Player?.HealthPct ?? -1;
				o["mana"] = client?.Player?.ManaPct ?? -1;
			});

			activeFightFirstActionLogged = true;
		}

		/// <summary>
		/// Anti-AFK (против статуса "away from keyboard"): мягко обновляем hardware event (событие ввода)
		/// с большим интервалом, чтобы WoW не помечал персонажа AFK во время долгих переходов.
		/// </summary>
		private void TrySendAntiAfkPulse()
		{
			if (client == null)
			{
				return;
			}

			var now = DateTime.UtcNow;
			if (lastAntiAfkPulseAt != DateTime.MinValue && now - lastAntiAfkPulseAt < AntiAfkPulseInterval)
			{
				return;
			}

			try
			{
				client.RefreshLastHardwareEvent();
				lastAntiAfkPulseAt = now;
				ThrottledDecisionLog("anti-afk-pulse", "anti-afk: keep-alive pulse sent", TimeSpan.FromMinutes(1));
			}
			catch
			{
				// Anti-AFK не должен ломать боевой цикл.
			}
		}

		private void ResetAdaptiveTargetSearch()
		{
			_navigation.ResetAdaptiveSearchPacing();
		}

		private bool ShouldEnablePanicDisengageForTarget(GameObject target)
		{
			if (target == null)
			{
				return false;
			}

			int entryId = (int)target.EntryID;
			if (entryId <= 0 || !_warlockLearning.TargetLearningByEntry.TryGetValue(entryId, out var stats) || stats == null)
			{
				return false;
			}

			return WarlockTargetingService.ComputeEntryLossStreak(stats) >= PanicDisengageLossStreakThreshold;
		}

		private static int ParseLuaInt(string value, int fallback)
		{
			if (Int32.TryParse(value, out var parsed))
			{
				return parsed;
			}

			return fallback;
		}

		private bool IsCombatActionTimingStrict()
		{
			if (client?.Player?.IsInCombat() == true)
			{
				return true;
			}

			return combatState == CombatState.Approach
				|| combatState == CombatState.Sustain
				|| combatState == CombatState.Burst
				|| combatState == CombatState.Emergency;
		}

		private TimeSpan CapCombatDelay(TimeSpan delay)
		{
			if (!IsCombatActionTimingStrict())
			{
				return delay;
			}

			int ms = Math.Max(1, (int)Math.Round(delay.TotalMilliseconds));
			return TimeSpan.FromMilliseconds(Math.Min(ms, CombatActionMaxDelayMs));
		}

		private int CapCombatDelayMs(int ms)
		{
			if (!IsCombatActionTimingStrict())
			{
				return ms;
			}

			return Math.Min(Math.Max(0, ms), CombatActionMaxDelayMs);
		}

		private bool CanRunThrottled(string actionKey, TimeSpan baseCooldown, int jitterMs)
		{
			var cooldown = CapCombatDelay(baseCooldown);
			int jitter = IsCombatActionTimingStrict() ? 0 : Math.Max(0, jitterMs);
			return scheduler.CanRun(actionKey, cooldown, jitter);
		}

		private ActionAttemptBlockers CaptureCombatActionBlockers(string actionKey, GameObject target, float distance)
		{
			var b = new ActionAttemptBlockers
			{
				Moving = client?.Player?.IsMoving() == true,
				Casting = client?.Player?.CastingSpellId != 0,
				Channeling = client?.Player?.ChannelSpellId != 0,
				LosBlocked = IsCurrentTargetLineOfSightBlocked(),
				InRangeShadowBolt = IsCurrentTargetInPrimaryRangedCastRange(),
				GcdLeftMs = ParseLuaInt(
					client.ExecLuaAndGetResult(
						"local s,d,e=GetSpellCooldown(61304); local rem=0; if e==1 and d and d>0 and s and s>0 then rem=math.max(0,(s+d-GetTime())*1000) end; sf_gcdLeft=math.floor(rem+0.5)",
						"sf_gcdLeft"),
					0),
				ActionDistance = distance
			};

			b.BanMs = GetSpellBanRemainingMs(actionKey);
			b.ExecuteWindow = target != null
				&& target.HealthPct > 0
				&& target.HealthPct <= GetWarlockExecuteHpThresholdByMode();
			return b;
		}

		private string ResolveActionAttemptFailureReason(string actionKey, ActionAttemptBlockers b)
		{
			if (client?.Player != null && client.Player.Health <= 0)
			{
				return "player_dead";
			}

			if (b.BanMs > 0)
			{
				return "spell_banned";
			}

			if (b.Casting || b.Channeling)
			{
				return "player_busy_casting";
			}

			if (b.GcdLeftMs > 0)
			{
				return "gcd_active";
			}

			if ((actionKey == "shadow_bolt" || actionKey == "fear" || actionKey == "cow")
				&& !b.InRangeShadowBolt)
			{
				return "range_blocked";
			}

			if (b.LosBlocked)
			{
				return "los_blocked";
			}

			if (client?.Player != null && client.Player.MaxMana > 0 && client.Player.ManaPct <= 0)
			{
				return "oom_or_no_resource";
			}

			return "cast_failed_unknown";
		}

		private void LogActionAttemptTiming(string actionKey, bool success, string reason, GameObject target, float distance, ActionAttemptBlockers b)
		{
			var now = DateTime.UtcNow;
			double sincePrevMs = lastCombatActionAttemptAt == DateTime.MinValue
				? -1
				: (now - lastCombatActionAttemptAt).TotalMilliseconds;
			lastCombatActionAttemptAt = now;

			long targetGuid = target?.GUID ?? 0;
			int entry = target != null ? (int)target.EntryID : 0;
			int sincePrevRounded = sincePrevMs < 0 ? -1 : (int)Math.Round(sincePrevMs);
			SafeDebugLog(
				$"action attempt timing: action={actionKey}, ok={(success ? 1 : 0)}, reason={reason}, sincePrevAttemptMs={sincePrevRounded}, target={targetGuid}, entry={entry}, dist={distance:F1}, moving={(b.Moving ? 1 : 0)}, casting={(b.Casting ? 1 : 0)}, channel={(b.Channeling ? 1 : 0)}, losBlocked={(b.LosBlocked ? 1 : 0)}, inRangeSB={(b.InRangeShadowBolt ? 1 : 0)}, gcdLeftMs={b.GcdLeftMs}, banMs={b.BanMs}");

			LearningTelemetry.Log("action_attempt_timing", o =>
			{
				o["action"] = actionKey;
				o["ok"] = success ? 1 : 0;
				o["reason"] = reason;
				o["sincePrevAttemptMs"] = sincePrevRounded;
				o["target"] = targetGuid;
				o["entry"] = entry;
				o["dist"] = Math.Round(distance, 2);
				o["moving"] = b.Moving ? 1 : 0;
				o["casting"] = b.Casting ? 1 : 0;
				o["channel"] = b.Channeling ? 1 : 0;
				o["losBlocked"] = b.LosBlocked ? 1 : 0;
				o["inRangeSB"] = b.InRangeShadowBolt ? 1 : 0;
				o["gcdLeftMs"] = b.GcdLeftMs;
				o["banMs"] = b.BanMs;
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
			});
		}

		private string BuildActionBlockersCompact(ActionAttemptBlockers b)
		{
			if (b == null)
			{
				return "none";
			}

			return $"mv={(b.Moving ? 1 : 0)},cast={(b.Casting ? 1 : 0)},ch={(b.Channeling ? 1 : 0)},los={(b.LosBlocked ? 1 : 0)},rng={(b.InRangeShadowBolt ? 1 : 0)},gcd={b.GcdLeftMs},ban={b.BanMs},exec={(b.ExecuteWindow ? 1 : 0)},d={b.ActionDistance:F1}";
		}

		private void LogWarlockDecisionTraceStart(GameObject target, IList<ScoredAction> orderedActions, IDictionary<string, ActionAttemptBlockers> blockersByAction)
		{
			if (target == null || orderedActions == null || orderedActions.Count == 0)
			{
				return;
			}

			var top = orderedActions.Take(4)
				.Select(a =>
				{
					ActionAttemptBlockers b = null;
					if (blockersByAction != null)
					{
						blockersByAction.TryGetValue(a.Key, out b);
					}
					return $"{a.Key}:{a.Score}<{a.Reason}>[{BuildActionBlockersCompact(b)}]";
				});
			string topSummary = string.Join(" | ", top);
			SafeDebugLog(
				$"decision trace start: target={target.GUID}, entry={(int)target.EntryID}, state={combatState.ToString().ToLowerInvariant()}, mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()}, top={topSummary}");
			LearningTelemetry.Log("decision_trace_start", o =>
			{
				o["target"] = target.GUID;
				o["entry"] = (int)target.EntryID;
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
				o["top"] = topSummary;
			});
		}

		private void LogWarlockDecisionTraceResult(GameObject target, string winnerAction, string winnerReason, int winnerScore, string outcome, string failSummary)
		{
			long targetGuid = target?.GUID ?? 0;
			int entry = target != null ? (int)target.EntryID : 0;
			string action = string.IsNullOrWhiteSpace(winnerAction) ? "none" : winnerAction;
			string reason = string.IsNullOrWhiteSpace(winnerReason) ? "none" : winnerReason;
			string outc = string.IsNullOrWhiteSpace(outcome) ? "unknown" : outcome;
			string fails = string.IsNullOrWhiteSpace(failSummary) ? "none" : failSummary;
			SafeDebugLog(
				$"decision trace result: target={targetGuid}, entry={entry}, winner={action}, why={reason}, score={winnerScore}, outcome={outc}, failed={fails}");
			LearningTelemetry.Log("decision_trace_result", o =>
			{
				o["target"] = targetGuid;
				o["entry"] = entry;
				o["winner"] = action;
				o["why"] = reason;
				o["score"] = winnerScore;
				o["outcome"] = outc;
				o["failed"] = fails;
			});
		}

		private bool IsCurrentTargetLineOfSightBlocked()
		{
			if (client?.Player == null)
			{
				return false;
			}

			long tgtGuid = _targeting != null ? _targeting.CurrentTargetGuid : 0;
			if (CombatSpellLosBridge.WasLineOfSightFailureForTarget(tgtGuid, SpellCastFailedLosWindow))
			{
				return true;
			}

			int losBlocked = ParseLuaInt(
				client.ExecLuaAndGetResult(
					"sf_losBlocked = (UnitExists('target') and (not UnitIsVisible('target'))) and 1 or 0",
					"sf_losBlocked"),
				0);
			return losBlocked == 1;
		}

		private bool IsCurrentTargetInPrimaryRangedCastRange()
		{
			if (client?.Player == null)
			{
				return false;
			}

			// Сначала слот из config; если SB перенесён на другую кнопку — IsSpellInRange по имени (RU/EN).
			int inRange = ParseLuaInt(
				client.ExecLuaAndGetResult(
					"sf_inRangeSB = 0; "
					+ "if UnitExists('target') then "
					+ $"if IsActionInRange({_warlockMl.SlotShadowBolt})==1 then sf_inRangeSB=1 "
					+ "elseif IsSpellInRange(\"Shadow Bolt\",\"target\")==1 then sf_inRangeSB=1 "
					+ "elseif IsSpellInRange(\"Стрела Тьмы\",\"target\")==1 then sf_inRangeSB=1 "
					+ "end end",
					"sf_inRangeSB"),
				0);
			if (inRange == 1)
			{
				return true;
			}

			// Запас: IsActionInRange/IsSpellInRange иногда nil (другой ранг/локаль/слот), а дистанция уже в типичном рейндже SB.
			GameObject t = GetCurrentTargetObject();
			if (t != null && t.Health > 0)
			{
				float d = client.Player.GetDistance(t);
				float yardCap = Math.Max(_resolvedRangedEngageDistance + 6f, 34f);
				if (d > 0f && d <= yardCap)
				{
					return true;
				}
			}

			return false;
		}

		private int GetSpellBanRemainingMs(string actionKey)
		{
			if (string.IsNullOrWhiteSpace(actionKey)
				|| !spellFailureTrackers.TryGetValue(actionKey, out var tracker)
				|| tracker == null)
			{
				return 0;
			}

			double ms = (tracker.BannedUntilUtc - DateTime.UtcNow).TotalMilliseconds;
			return ms > 0 ? (int)Math.Round(ms) : 0;
		}

		private void LogDelayBreakdown(string trigger, long targetGuid, int targetEntry, double sinceFightStartMs)
		{
			if (client?.Player == null)
			{
				return;
			}

			int moving01 = client.Player.IsMoving() ? 1 : 0;
			int casting01 = client.Player.CastingSpellId != 0 ? 1 : 0;
			int channel01 = client.Player.ChannelSpellId != 0 ? 1 : 0;
			int targetLost01 = client.Player.TargetGUID != 0 && targetGuid != 0 && client.Player.TargetGUID != targetGuid ? 1 : 0;
			int losBlocked01 = ParseLuaInt(
				client.ExecLuaAndGetResult("sf_losBlocked = (UnitExists('target') and (not UnitIsVisible('target'))) and 1 or 0", "sf_losBlocked"),
				0);
			int inRange01 = ParseLuaInt(
				client.ExecLuaAndGetResult("sf_sbInRange = (UnitExists('target') and IsSpellInRange('Shadow Bolt','target')==1) and 1 or 0", "sf_sbInRange"),
				0);
			int gcdLeftMs = ParseLuaInt(
				client.ExecLuaAndGetResult(
					"local s,d,e=GetSpellCooldown(61304); local rem=0; if e==1 and d and d>0 and s and s>0 then rem=math.max(0,(s+d-GetTime())*1000) end; sf_gcdLeft=math.floor(rem+0.5)",
					"sf_gcdLeft"),
				0);
			int castLeftMs = ParseLuaInt(
				client.ExecLuaAndGetResult(
					"local _,_,_,st,et=UnitCastingInfo('player'); local rem=0; if st and et then rem=math.max(0, et-GetTime()*1000) end; sf_castLeft=math.floor(rem+0.5)",
					"sf_castLeft"),
				0);
			int channelLeftMs = ParseLuaInt(
				client.ExecLuaAndGetResult(
					"local _,_,_,st,et=UnitChannelInfo('player'); local rem=0; if st and et then rem=math.max(0, et-GetTime()*1000) end; sf_channelLeft=math.floor(rem+0.5)",
					"sf_channelLeft"),
				0);

			int banFearMs = GetSpellBanRemainingMs("fear");
			int banCowMs = GetSpellBanRemainingMs("cow");
			int banSbMs = GetSpellBanRemainingMs("shadow_bolt");
			int banCoaMs = GetSpellBanRemainingMs("coa");
			int banCorMs = GetSpellBanRemainingMs("corruption");
			int banImmoMs = GetSpellBanRemainingMs("immolate");
			double sinceFightStartSafe = sinceFightStartMs >= 0 ? sinceFightStartMs : -1;

			SafeDebugLog(
				$"delay breakdown: trigger={trigger}, target={targetGuid}, entry={targetEntry}, sinceFightStartMs={sinceFightStartSafe:F0}, state={combatState.ToString().ToLowerInvariant()}, mode={_warlockLearning.CombatLearningMode.ToString().ToLowerInvariant()}, moving={moving01}, casting={casting01}, channel={channel01}, targetLost={targetLost01}, losBlocked={losBlocked01}, inRangeSB={inRange01}, gcdLeftMs={gcdLeftMs}, castLeftMs={castLeftMs}, channelLeftMs={channelLeftMs}, banFearMs={banFearMs}, banCowMs={banCowMs}, banSbMs={banSbMs}, banCoaMs={banCoaMs}, banCorMs={banCorMs}, banImmoMs={banImmoMs}");
			LearningTelemetry.Log("delay_breakdown", o =>
			{
				o["trigger"] = trigger;
				o["target"] = targetGuid;
				o["entry"] = targetEntry;
				o["sinceFightStartMs"] = sinceFightStartSafe < 0 ? -1 : Math.Round(sinceFightStartSafe, 0);
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
				o["moving"] = moving01;
				o["casting"] = casting01;
				o["channel"] = channel01;
				o["targetLost"] = targetLost01;
				o["losBlocked"] = losBlocked01;
				o["inRangeSB"] = inRange01;
				o["gcdLeftMs"] = gcdLeftMs;
				o["castLeftMs"] = castLeftMs;
				o["channelLeftMs"] = channelLeftMs;
				o["banFearMs"] = banFearMs;
				o["banCowMs"] = banCowMs;
				o["banSbMs"] = banSbMs;
				o["banCoaMs"] = banCoaMs;
				o["banCorMs"] = banCorMs;
				o["banImmoMs"] = banImmoMs;
			});
		}

		private bool IsAttackable(GameObject obj)
		{
			try
			{
				var reaction = client.ControlInterface.remoteControl.CGUnit_C__UnitReaction(
					client.Player.GetAddress(),
					obj.GetAddress());

				return reaction <= UnitReaction.Neutral;
			}
			catch
			{
				return false;
			}
		}

		private GameObject GetCurrentTargetObject()
		{
			if (_targeting.CurrentTargetGuid == 0 || client.ObjectManager == null)
			{
				return null;
			}

			return client.ObjectManager.FirstOrDefault(obj => obj.GUID == _targeting.CurrentTargetGuid);
		}

		private bool IsTargetValid(GameObject target)
		{
			return target != null && target.Health > 0;
		}

		/// <summary>Низкие ресурсы — не подбирать новую цель и не идти в атаку.</summary>
		private bool IsResourceTooLowForNewCombat()
		{
			var p = client.Player;
			int lowResourcePctThreshold = _runtimeTactics.GetLowResourceThresholdOrDefault(LowResourcePctThreshold);
			if (p.HealthPct < lowResourcePctThreshold)
			{
				return true;
			}

			if (p.MaxMana > 0 && p.ManaPct < lowResourcePctThreshold)
			{
				return true;
			}

			return false;
		}

		/// <summary>Уже в процессе боя с текущей целью — не сбрасываем, даже если HP/мана упали ниже порога.</summary>
		private bool IsCommittedToCurrentEngagement()
		{
			// Важно: IsInCombat/IsAutoAttacking слишком широкие сигналы.
			// Они могут быть true, когда нас просто бьют, но мы ещё НЕ должны начинать новый бой при низких ресурсах.
			// "Committed" считаем только если реально начали engagement с текущей зафиксированной целью.
			return _targeting.CurrentTargetGuid != 0
				&& (interactionStarted || attackStarted || action2Pressed || inEngageMode);
		}

		private void EnsureTargetSelected(GameObject target)
		{
			if (target == null || client?.Player == null)
			{
				return;
			}

			if (client.Player.TargetGUID == target.GUID)
			{
				return;
			}

			client.ControlInterface.remoteControl.SelectUnit(target.GUID);
		}

		private void ThrottledEnsureTargetSelected(GameObject target)
		{
			if (!CanRunThrottled("interact", InteractInterval, 80))
			{
				return;
			}

			EnsureTargetSelected(target);
		}

		private void FaceTarget(GameObject target, bool force = false, Vector3? targetCoordsOverride = null)
		{
			if (target == null || client.Player == null)
			{
				return;
			}

			if (!force && !CanRunThrottled("face", nextFaceInterval, 60))
			{
				return;
			}

			var targetGuid = target.GUID;
			var targetCoords = targetCoordsOverride ?? target.Coordinates;
			float desiredAngle = client.Player.Coordinates.AngleBetween(targetCoords);
			float currentAngle = client.Player.Rotation;
			float delta = NormalizeAngle(desiredAngle - currentAngle);
			float deltaDegrees = Math.Abs(ToDegrees(delta));
			if (!force && deltaDegrees < DeadZoneAngleDegrees)
			{
				return;
			}

			float facingAngle;
			if (force)
			{
				float forceJitter = ToRadians((float)((SFUtil.RandomGenerator.NextDouble() * 2 - 1) * 1.0f));
				facingAngle = desiredAngle + forceJitter;
			}
			else
			{
				float maxStep = ToRadians(MaxTurnStepDegrees);
				float clampedDelta = Clamp(delta, -maxStep, maxStep);
				float jitter = ToRadians((float)((SFUtil.RandomGenerator.NextDouble() * 2 - 1) * AimJitterDegrees));
				facingAngle = currentAngle + clampedDelta + jitter;
			}

			client.ControlInterface.remoteControl.CGPlayer_C__ClickToMove(
				client.Player.GetAddress(),
				ClickToMoveType.Face,
				ref targetGuid,
				ref targetCoords,
				facingAngle);

			nextFaceInterval = force
				? CapCombatDelay(TimeSpan.FromMilliseconds(SFUtil.RandomGenerator.Next(120, 201)))
				: CapCombatDelay(TimeSpan.FromMilliseconds(SFUtil.RandomGenerator.Next(250, 401)));
		}

		private void PressAction2(GameObject target)
		{
			if (target == null || client?.Player == null)
			{
				return;
			}

			// Если цели нет, пробуем выбрать ближайшего врага как при нажатии Tab.
			if (client.Player.TargetGUID == 0)
			{
				client.ExecLua("TargetNearestEnemy()");
			}

			EnsureTargetSelected(target);
			FaceTarget(target, true);

			// Warlock: основной урон — SB по имени/слоту из ML; иначе старый fallback по slotAttack (часто «2» не урон у тестового чара).
			if (IsWarlockProfile())
			{
				if (!TryCastByNameOrSlot(_warlockMl.SlotShadowBolt, "Shadow Bolt", "Стрела Тьмы"))
				{
					client.ExecLua($"UseAction({_warlockMl.SlotAttack})");
				}
			}
			else
			{
				client.ExecLua($"UseAction({_warlockMl.SlotAttack})");
			}
		}

		private void ResetTargetState()
		{
			_targeting.ClearCurrentTargetGuid();
			interactionStarted = false;
			attackStarted = false;
			action2Pressed = false;
			lastAttackAttemptAt = DateTime.MinValue;
			_navigation.ResetMovementCoupledToTarget();
			inRangeStableTicks = 0;
			inEngageMode = false;
			enteredEngageAt = DateTime.MinValue;
			attackBaselineHealth = -1;
			attackValidationDeadline = DateTime.MinValue;
			stationarySince = DateTime.MinValue;
			attackValidated = false;
			attackValidationFailures = 0;
			lastCombatStallCheckAt = DateTime.MinValue;
			lastCombatProgressAt = DateTime.UtcNow;
			lastRetargetAttemptAt = DateTime.MinValue;
			idleWatchStartedAt = DateTime.MinValue;
			idleWatchLastLogAt = DateTime.MinValue;
			ResetBanditFightStateForTargetLoss();
			// Радиус поиска не сбрасываем здесь, чтобы после потери цели не откатываться мгновенно.
			scheduler.Reset();
		}

		private void UpdateCombatProgressStamp(GameObject target, float distance)
		{
			if (target == null || client.Player == null)
			{
				return;
			}

			// Считаем, что прогресс в бою есть: атакуем, кастуем, двигаемся к цели,
			// цель в execute window (добивание), или цель реально теряет HP.
			float disengageRef = IsRangedCombatProfile() ? _resolvedRangedDisengageDistance : DisengageDistance;
			bool hasProgress = client.Player.IsAutoAttacking()
				|| client.Player.IsCastingOrChanneling()
				|| client.Player.IsMoving()
				|| distance > disengageRef
				|| target.HealthPct > 0 && target.HealthPct <= GetWarlockExecuteHpThresholdByMode();

			if (!hasProgress && _targeting.LearningLastTargetGuid == target.GUID && _targeting.LearningLastTargetHealth > 0)
			{
				hasProgress = target.Health > 0 && target.Health < _targeting.LearningLastTargetHealth;
			}
			if (hasProgress)
			{
				lastCombatProgressAt = DateTime.UtcNow;
			}
		}

		private bool TryRecoverFromCombatStall(GameObject currentTarget, float distance)
		{
			var p = client.Player;
			if (p == null || currentTarget == null)
			{
				return false;
			}

			if (!p.IsInCombat())
			{
				return false;
			}

			var now = DateTime.UtcNow;
			if (lastCombatStallCheckAt != DateTime.MinValue && now - lastCombatStallCheckAt < CapCombatDelay(CombatStallCheckInterval))
			{
				return false;
			}
			lastCombatStallCheckAt = now;

			bool idle = !p.IsAutoAttacking() && !p.IsCastingOrChanneling() && !p.IsMoving();
			bool noProgressTooLong = now - lastCombatProgressAt >= CombatStallMaxWithoutProgress;
			if (!idle || !noProgressTooLong)
			{
				return false;
			}

			SafeDebugLog($"combat stall detected: hp={p.HealthPct}, mana={p.ManaPct}, target={currentTarget.GUID}, dist={distance:F2}, inEngage={inEngageMode}");
			LogNearbyHostilesSnapshot("stall-detected", currentTarget.GUID);

			// Шаг 1: если цель вне ближней дистанции — принудительно выходим в режим подхода.
			if (distance > EngageDistance + 0.8f)
			{
				inEngageMode = false;
				inRangeStableTicks = 0;
				_navigation.ThrottledNavigate(currentTarget.Coordinates);
				lastCombatProgressAt = DateTime.UtcNow;
				SafeDebugLog($"stall recovery: resume navigation to target {currentTarget.GUID}");
				return true;
			}

			// Шаг 2: пробуем перетаргет, если текущий target потерян/некорректен.
			if (now - lastRetargetAttemptAt >= CapCombatDelay(RetargetAttemptInterval))
			{
				lastRetargetAttemptAt = now;
				if (TrySmartRetargetForWarlockPack(currentTarget, now))
				{
					lastCombatProgressAt = DateTime.UtcNow;
					return true;
				}

				try
				{
					client.ExecLua("TargetNearestEnemy()");
					var selectedGuid = client.Player.TargetGUID;
					if (selectedGuid != 0 && selectedGuid != _targeting.CurrentTargetGuid)
					{
						var newTarget = client.ObjectManager?.FirstOrDefault(obj => obj != null && obj.GUID == selectedGuid && obj.Health > 0);
						if (newTarget != null)
						{
							_targeting.CurrentTargetGuid = newTarget.GUID;
							PrimeAttackValidation(newTarget);
							interactionStarted = false;
							attackStarted = false;
							action2Pressed = false;
							inEngageMode = false;
							inRangeStableTicks = 0;
							lastCombatProgressAt = DateTime.UtcNow;
							SafeDebugLog($"stall recovery: retargeted to {newTarget.GUID}");
							LogNearbyHostilesSnapshot("stall-retarget-success", newTarget.GUID);
							return true;
						}
					}
				}
				catch (Exception ex)
				{
					SafeDebugLog($"stall recovery retarget error: {ex.Message}");
				}
			}

			// Шаг 3: форсим face + attack для "разморозки" ротации.
			try
			{
				if (_navigation.TryRepositionForTargetLos(currentTarget, "stall_force_attack_guard"))
				{
					lastCombatProgressAt = DateTime.UtcNow;
					return true;
				}

				ThrottledEnsureTargetSelected(currentTarget);
				FaceTarget(currentTarget, true, currentTarget.Coordinates);
				client.CastSpell("Attack");
				client.ExecLua($"UseAction({_warlockMl.SlotAttack})");
				lastAttackAttemptAt = DateTime.UtcNow;
				lastCombatProgressAt = DateTime.UtcNow;
				SafeDebugLog($"stall recovery: forced attack on {currentTarget.GUID}");
				LogNearbyHostilesSnapshot("stall-force-attack", currentTarget.GUID);
				return true;
			}
			catch (Exception ex)
			{
				SafeDebugLog($"stall recovery force attack error: {ex.Message}");
			}

			return false;
		}

		private void LogNearbyHostilesSnapshot(string reason, long focusGuid)
		{
			try
			{
				if (client.Player == null || client.ObjectManager == null)
				{
					return;
				}

				var nearby = client.ObjectManager
					.Where(obj => obj != null)
					.Where(obj => obj.Type == GameObjectType.Unit)
					.Where(obj => obj.Health > 0)
					.Where(IsAttackable)
					.Select(obj => new
					{
						obj.GUID,
						Distance = client.Player.GetDistance(obj),
						obj.Health,
						obj.HealthPct
					})
					.Where(x => x.Distance <= Math.Max(_navigation.AdaptiveTargetDistance, BaseTargetDistance))
					.OrderBy(x => x.Distance)
					.Take(3)
					.ToList();

				if (!nearby.Any())
				{
					SafeDebugLog($"{reason}: nearbyHostiles=none");
					return;
				}

				var lines = nearby
					.Select((x, idx) =>
						$"{idx + 1}) guid={x.GUID}, dist={x.Distance:F2}, hp={x.Health}, hpPct={x.HealthPct}, focus={(x.GUID == focusGuid ? 1 : 0)}");
				SafeDebugLog($"{reason}: nearbyHostiles => {string.Join(" | ", lines)}");
			}
			catch (Exception ex)
			{
				SafeDebugLog($"{reason}: snapshot error: {ex.Message}");
			}
		}

		private void TryLogIdleWatchdog(GameObject currentTarget)
		{
			if (client?.Player == null)
			{
				idleWatchStartedAt = DateTime.MinValue;
				idleWatchLastLogAt = DateTime.MinValue;
				return;
			}

			var now = DateTime.UtcNow;
			bool idleNow = !client.Player.IsInCombat()
				&& !client.Player.IsMoving()
				&& !client.Player.IsCastingOrChanneling()
				&& !interactionStarted
				&& !attackStarted
				&& !action2Pressed;
			if (!idleNow)
			{
				idleWatchStartedAt = DateTime.MinValue;
				idleWatchLastLogAt = DateTime.MinValue;
				return;
			}

			var pos = client.Player.Coordinates;
			if (idleWatchStartedAt == DateTime.MinValue)
			{
				idleWatchStartedAt = now;
				idleWatchAnchorPos = pos;
				return;
			}

			float dx = idleWatchAnchorPos.x - pos.x;
			float dy = idleWatchAnchorPos.y - pos.y;
			float dz = idleWatchAnchorPos.z - pos.z;
			float drift = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
			if (drift > 1.25f)
			{
				idleWatchStartedAt = now;
				idleWatchLastLogAt = DateTime.MinValue;
				idleWatchAnchorPos = pos;
				return;
			}

			var idleFor = now - idleWatchStartedAt;
			if (idleFor < IdleWatchDetectAfter)
			{
				return;
			}

			if (idleWatchLastLogAt != DateTime.MinValue && now - idleWatchLastLogAt < IdleWatchLogInterval)
			{
				return;
			}

			idleWatchLastLogAt = now;
			long targetGuid = currentTarget?.GUID ?? _targeting.CurrentTargetGuid;
			SafeDebugLog(
				$"idle watchdog: idleForSec={idleFor.TotalSeconds:F0}, target={targetGuid}, hp={client.Player.HealthPct}, mana={client.Player.ManaPct}, inCombat={(client.Player.IsInCombat() ? 1 : 0)}");
			LogNearbyHostilesSnapshot("idle-watchdog", targetGuid);
			LearningTelemetry.Log("idle_watchdog", o =>
			{
				o["idleForSec"] = Math.Round(idleFor.TotalSeconds, 1);
				o["target"] = targetGuid;
				o["hp"] = client.Player.HealthPct;
				o["mana"] = client.Player.ManaPct;
				o["inCombat"] = client.Player.IsInCombat() ? 1 : 0;
				o["state"] = combatState.ToString().ToLowerInvariant();
			});
		}

		private void SafeDebugLog(string message)
		{
			var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
			try
			{
				lock (logLock)
				{
					var dir = Path.GetDirectoryName(debugLogPath);
					if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
					{
						Directory.CreateDirectory(dir);
					}

					File.AppendAllText(debugLogPath, line);
					LastPrimaryDebugLogError = null;
				}
			}
			catch (Exception ex)
			{
				LastPrimaryDebugLogError = ex.Message;
				TryAppendFallbackDebugLog(line, ex);
			}
		}

		private static void TryAppendFallbackDebugLog(string line, Exception primaryEx)
		{
			try
			{
				string root = Path.Combine(
					Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
					"SpellFire",
					"Primer");
				Directory.CreateDirectory(root);
				string path = Path.Combine(root, "combat-movement-fallback.log");
				File.AppendAllText(
					path,
					$"[fallback primary={primaryEx.GetType().Name}: {primaryEx.Message}] {line}");
			}
			catch
			{
			}
		}

		private void ThrottledDecisionLog(string key, string message, TimeSpan? interval = null)
		{
			var cooldown = interval ?? TimeSpan.FromMilliseconds(900);
			var now = DateTime.UtcNow;
			if (decisionLogThrottleUntil.TryGetValue(key, out var nextAt) && now < nextAt)
			{
				return;
			}

			decisionLogThrottleUntil[key] = now + cooldown;
			SafeDebugLog(message);
		}

		private void PrimeAttackValidation(GameObject target)
		{
			if (target == null)
			{
				return;
			}

			attackBaselineHealth = target.Health;
			attackValidationDeadline = DateTime.UtcNow + AttackValidationWindow;
			stationarySince = DateTime.MinValue;
			attackValidated = false;
			attackValidationFailures = 0;
		}

		private void UpdateAttackValidation(GameObject target)
		{
			if (target == null || attackValidated || attackBaselineHealth <= 0)
			{
				return;
			}

			// Пока идёт каст/чаннел, ждём завершения, иначе получаем ложный "провал атаки".
			if (client.Player.IsCastingOrChanneling())
			{
				stationarySince = DateTime.MinValue;
				attackValidationDeadline = DateTime.UtcNow + AttackValidationWindow;
				return;
			}

			// В движении удар часто не проходит, поэтому не считаем это провалом атаки.
			if (client.Player.IsMoving())
			{
				stationarySince = DateTime.MinValue;
				attackValidationDeadline = DateTime.UtcNow + AttackValidationWindow;
				return;
			}

			if (stationarySince == DateTime.MinValue)
			{
				stationarySince = DateTime.UtcNow;
			}

			if (DateTime.UtcNow - stationarySince < CapCombatDelay(AttackValidationStationaryTime))
			{
				return;
			}

			if (target.Health < attackBaselineHealth)
			{
				attackValidated = true;
				attackValidationFailures = 0;
				return;
			}

			if (DateTime.UtcNow < attackValidationDeadline)
			{
				return;
			}

			attackValidationFailures++;
			if (attackValidationFailures < AttackValidationMissesBeforeBlacklist)
			{
				attackBaselineHealth = target.Health;
				attackValidationDeadline = DateTime.UtcNow + AttackValidationWindow;
				stationarySince = DateTime.MinValue;
				return;
			}

			// Если урон так и не пошёл в нескольких окнах, цель вероятно недоступна.
			_navigation.MarkTargetAsUnavailable(target.GUID);
			ResetTargetState();
		}

		private static float NormalizeAngle(float angle)
		{
			while (angle > Math.PI) angle -= (float)(2 * Math.PI);
			while (angle < -Math.PI) angle += (float)(2 * Math.PI);
			return angle;
		}

		private static float Clamp(float value, float min, float max)
		{
			if (value < min) return min;
			if (value > max) return max;
			return value;
		}

		private static float ToDegrees(float radians)
		{
			return radians * 180f / (float)Math.PI;
		}

		private static float ToRadians(float degrees)
		{
			return degrees * (float)Math.PI / 180f;
		}

		internal void OnAfterSolutionStop()
		{
			ResetTargetState();
		}

		internal void DisposeWork()
		{
			_navigation.DisposeNavClient();
		}

		private sealed class ActionAttemptBlockers
		{
			public bool Moving { get; set; }
			public bool Casting { get; set; }
			public bool Channeling { get; set; }
			public bool LosBlocked { get; set; }
			public bool InRangeShadowBolt { get; set; }
			public bool ExecuteWindow { get; set; }
			public int GcdLeftMs { get; set; }
			public int BanMs { get; set; }
			public float ActionDistance { get; set; }
		}

		internal sealed class TargetLearningStats
		{
			public Queue<bool> Outcomes { get; } = new Queue<bool>();
			public int Fights { get; set; }
			public int Kills { get; set; }
			public int Deaths { get; set; }
			public double AvgTtk { get; set; }
			public double AvgIncomingDps { get; set; }
			public int CastAttempts { get; set; }
			public int CastFails { get; set; }
			public double CastFailRate { get; set; }
		}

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
			public Dictionary<string, TargetLearningStatsPersistence> TargetStats { get; set; } = new Dictionary<string, TargetLearningStatsPersistence>();
		}

		private sealed class SpellFailureTracker
		{
			public int Attempts { get; set; }
			public int Fails { get; set; }
			public int FailStreak { get; set; }
			public DateTime BannedUntilUtc { get; set; }
		}

		internal sealed class ScoredAction
		{
			public string Key { get; set; }
			public int Score { get; set; }
			public int Slot { get; set; }
			public string[] SpellNames { get; set; }
			public string Reason { get; set; }

			public static ScoredAction Cast(string key, int score, int slot, string spellNameA, string spellNameB, string reason)
			{
				return new ScoredAction
				{
					Key = key,
					Score = score,
					Slot = slot,
					SpellNames = new[] { spellNameA, spellNameB },
					Reason = reason
				};
			}
		}

		internal enum CombatLearningMode
		{
			Safe,
			Normal,
			Aggressive
		}

		internal enum CombatState
		{
			Search,
			Approach,
			Burst,
			Sustain,
			Emergency,
			CorpseRun
		}
	}
}
