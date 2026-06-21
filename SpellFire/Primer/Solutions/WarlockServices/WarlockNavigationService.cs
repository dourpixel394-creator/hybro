using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpellFire.Primer.Navigation;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Движение, Ameisen nav-server, detour/anti-stuck, corpse-run pathing, hotspot roam, временный blacklist целей.
	/// </summary>
	internal sealed class WarlockNavigationService
	{
		private const float BaseTargetDistance = 80f;
		private const float MaxAdaptiveTargetDistance = 180f;
		private const float AdaptiveTargetDistanceStep = 20f;
		private static readonly TimeSpan NavigateInterval = TimeSpan.FromMilliseconds(250);
		private static readonly TimeSpan NavPathRequestInterval = TimeSpan.FromMilliseconds(1200);
		private const float NavPathDestinationUpdateDistance = 4f;
		private const float NavWaypointReachDistance = 2.5f;
		private const float NavFinalReachDistance = 3f;
		private static readonly TimeSpan NavRoutingLogInterval = TimeSpan.FromSeconds(8);
		private static readonly TimeSpan StuckTimeout = TimeSpan.FromSeconds(1.55);
		private static readonly TimeSpan StuckCheckInterval = TimeSpan.FromMilliseconds(300);
		private const float MinProgressDistance = 0.2f;
		private const float MinForwardProgressPerCheck = 0.07f;
		private const float MinMicroMotion = 0.04f;
		private static readonly TimeSpan DetourTimeout = TimeSpan.FromSeconds(3);
		private const float DetourReachDistance = 1.5f;
		private static readonly TimeSpan InvalidTargetCooldown = TimeSpan.FromSeconds(10);
		private static readonly TimeSpan ExtendedInvalidTargetCooldown = TimeSpan.FromSeconds(45);
		private static readonly TimeSpan HardInvalidTargetCooldown = TimeSpan.FromMinutes(3);
		private const int MaxDetourAttemptsBeforeDropTarget = 6;
		private const float BaseDetourSideStep = 5f;
		private const float BaseDetourForwardStep = 4f;
		private const float MaxDetourScale = 2.2f;
		private const float UnstuckTurnStepDegrees = 16f;
		private const float UnstuckFacingDeadZoneDegrees = 6f;
		private static readonly TimeSpan CorpseRunStuckCheckInterval = TimeSpan.FromMilliseconds(450);
		private static readonly TimeSpan CorpseRunStuckTimeout = TimeSpan.FromSeconds(2.1);
		private const float CorpseRunMinProgress = 0.22f;
		private const float CorpseRunDetourSideStep = 7f;
		private const float CorpseRunDetourForwardStep = 3f;
		private static readonly TimeSpan HotspotNavigateInterval = TimeSpan.FromMilliseconds(800);
		private static readonly TimeSpan HotspotTimeout = TimeSpan.FromSeconds(45);
		private const float HotspotReachDistance = 18f;

		private readonly Client client;
		private readonly AmeisenNavClient navClient;
		private readonly ActionScheduler scheduler;
		private readonly WarlockNavigationCallbacks coordination;
		private readonly Action<string> safeDebugLog;
		private readonly Func<TimeSpan, TimeSpan> capCombatDelay;
		private readonly Func<bool> isCombatActionTimingStrict;

		private readonly List<Vector3> navWaypoints = new List<Vector3>();
		private int navWaypointIndex;
		private Vector3 navPathDestination = Vector3.Zero;
		private DateTime lastNavPathRequestAt = DateTime.MinValue;
		private bool? lastNavRoutingViaServer;
		private DateTime lastNavRoutingLogAt = DateTime.MinValue;

		private Vector3 detourPoint = Vector3.Zero;
		private DateTime detourSince = DateTime.MinValue;
		private int detourAttempts;
		private bool wallEscapeTurnActive;
		private float wallEscapeTargetFacing;

		private DateTime stuckSince = DateTime.MinValue;
		private DateTime lastStuckCheckAt = DateTime.MinValue;
		private TimeSpan stagnantDuration = TimeSpan.Zero;
		private float lastDistanceToTarget = float.MaxValue;
		private Vector3 lastPlayerPosition = Vector3.Zero;

		private Vector3 corpseRunLastPosition = Vector3.Zero;
		private DateTime corpseRunLastCheckAt = DateTime.MinValue;
		private TimeSpan corpseRunStagnantFor = TimeSpan.Zero;
		private Vector3 corpseRunDetourPoint = Vector3.Zero;
		private DateTime corpseRunDetourUntil = DateTime.MinValue;

		private int noTargetStreak;
		private float adaptiveTargetDistance = BaseTargetDistance;
		private DateTime lastHotspotNavigateAt = DateTime.MinValue;
		private DateTime hotspotStartedAt = DateTime.MinValue;
		private LevelingHotspot currentHotspot;

		private readonly Dictionary<long, DateTime> temporarilyIgnoredTargets = new Dictionary<long, DateTime>();
		private readonly Dictionary<long, int> invalidTargetFailures = new Dictionary<long, int>();

		public WarlockNavigationService(
			Client client,
			AmeisenNavClient navClient,
			ActionScheduler scheduler,
			WarlockNavigationCallbacks coordination,
			Action<string> safeDebugLog,
			Func<TimeSpan, TimeSpan> capCombatDelay,
			Func<bool> isCombatActionTimingStrict)
		{
			this.client = client;
			this.navClient = navClient;
			this.scheduler = scheduler;
			this.coordination = coordination;
			this.safeDebugLog = safeDebugLog;
			this.capCombatDelay = capCombatDelay;
			this.isCombatActionTimingStrict = isCombatActionTimingStrict;
		}

		internal void DisposeNavClient()
		{
			navClient?.Dispose();
		}

		internal void StopMovementOnly()
		{
			if (client?.Player == null)
			{
				return;
			}

			try
			{
				client.ControlInterface.remoteControl.CGPlayer_C__ClickToMoveStop(client.Player.GetAddress());
			}
			catch
			{
			}
		}

		internal static AmeisenNavClient BuildNavClient(Action<string> log)
		{
			try
			{
				var global = SFConfig.Global;
				if (global == null)
				{
					log("NAV_SERVER: OFF, global config missing");
					return null;
				}

				string host = string.IsNullOrWhiteSpace(global.NavServerHost) ? "127.0.0.1" : global.NavServerHost;
				int port = global.NavServerPort > 0 ? global.NavServerPort : 47110;
				string configuredExe = global.NavServerExePath;
				string exePath = NavServerProcessWarmup.ResolveExecutablePath(global);
				bool autoStart = global.NavServerAutoStart;
				if (string.IsNullOrWhiteSpace(configuredExe) && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
				{
					autoStart = true;
				}

				log($"NAV_SERVER: configured host={host}:{port}, autoStart={autoStart}, exe={(string.IsNullOrWhiteSpace(exePath) ? "none" : exePath)}");
				return new AmeisenNavClient(host, port, exePath, autoStart, msg => log(msg));
			}
			catch (Exception ex)
			{
				log($"nav: build client failed, {ex.Message}");
				return null;
			}
		}

		private bool CanRunThrottled(string actionKey, TimeSpan baseCooldown, int jitterMs)
		{
			var cooldown = capCombatDelay(baseCooldown);
			int jitter = isCombatActionTimingStrict() ? 0 : Math.Max(0, jitterMs);
			return scheduler.CanRun(actionKey, cooldown, jitter);
		}

		/// <summary>
		/// Throttled движение к точке: при доступном nav-server запрашивается путь и по очереди вызывается
		/// <see cref="Client.Navigate"/> к промежуточным waypoints (в клиенте это CTM); если пути нет — прямой <see cref="Client.Navigate"/> к цели.
		/// </summary>
		public void ThrottledNavigate(Vector3 destination)
		{
			if (!CanRunThrottled("navigate", NavigateInterval, 70))
			{
				return;
			}

			bool usedNavServer = TryNavigateViaNavServer(destination);
			if (!usedNavServer)
			{
				client.Navigate(destination);
			}

			LogNavRoutingMode(usedNavServer);
		}

		internal void HandleNoTargetAvailable()
		{
			noTargetStreak++;
			float prevDistance = adaptiveTargetDistance;
			adaptiveTargetDistance = Math.Min(MaxAdaptiveTargetDistance, adaptiveTargetDistance + AdaptiveTargetDistanceStep);

			if (noTargetStreak >= 2 && client.Player != null)
			{
				float heading = client.Player.Rotation;
				float step = 14f + Math.Min(noTargetStreak, 5) * 3f;
				var pos = client.Player.Coordinates;
				var roamPoint = new Vector3(
					pos.x + (float)Math.Cos(heading) * step,
					pos.y + (float)Math.Sin(heading) * step,
					pos.z);
				ThrottledNavigate(roamPoint);
			}

			if (noTargetStreak >= 3)
			{
				TryNavigateToRecommendedHotspot();
			}

			if (Math.Abs(prevDistance - adaptiveTargetDistance) > 0.1f)
			{
				safeDebugLog($"no target: streak={noTargetStreak}, searchRadius={adaptiveTargetDistance:F0}");
			}
		}

		internal void ResetAdaptiveSearchPacing()
		{
			noTargetStreak = 0;
			adaptiveTargetDistance = BaseTargetDistance;
			currentHotspot = null;
			hotspotStartedAt = DateTime.MinValue;
		}

		internal float AdaptiveTargetDistance => adaptiveTargetDistance;

		internal bool IsTargetTemporarilyIgnored(long guid)
		{
			return temporarilyIgnoredTargets.ContainsKey(guid);
		}

		internal void CleanupIgnoredTargets()
		{
			if (!temporarilyIgnoredTargets.Any())
			{
				return;
			}

			var expired = temporarilyIgnoredTargets
				.Where(pair => pair.Value <= DateTime.UtcNow)
				.Select(pair => pair.Key)
				.ToList();

			foreach (var guid in expired)
			{
				temporarilyIgnoredTargets.Remove(guid);
			}
		}

		internal void MarkTargetAsUnavailable(long targetGuid)
		{
			if (targetGuid == 0)
			{
				return;
			}

			if (!invalidTargetFailures.TryGetValue(targetGuid, out var failures))
			{
				failures = 0;
			}

			failures++;
			invalidTargetFailures[targetGuid] = failures;

			var now = DateTime.UtcNow;
			if (failures >= 3)
			{
				temporarilyIgnoredTargets[targetGuid] = now + HardInvalidTargetCooldown;
			}
			else if (failures == 2)
			{
				temporarilyIgnoredTargets[targetGuid] = now + ExtendedInvalidTargetCooldown;
			}
			else
			{
				temporarilyIgnoredTargets[targetGuid] = now + InvalidTargetCooldown;
			}
		}

		internal void ResetMovementCoupledToTarget()
		{
			stuckSince = DateTime.MinValue;
			lastStuckCheckAt = DateTime.MinValue;
			stagnantDuration = TimeSpan.Zero;
			lastDistanceToTarget = float.MaxValue;
			lastPlayerPosition = Vector3.Zero;
			ClearDetour();
			wallEscapeTurnActive = false;
		}

		internal bool TryRepositionForTargetLos(GameObject target, string reason)
		{
			if (target == null || client?.Player == null)
			{
				return false;
			}

			coordination.ThrottledEnsureTargetSelected(target);
			if (!coordination.IsCurrentTargetLineOfSightBlocked())
			{
				return false;
			}

			var me = client.Player.Coordinates;
			var enemy = target.Coordinates;
			float angleToTarget = me.AngleBetween(enemy);
			float side = (target.GUID % 2L == 0) ? 1f : -1f;
			float step = 4.5f + (float)Math.Min(2.0, Math.Max(0.0, client.Player.GetDistance(target) / 10.0));
			float sideAngle = angleToTarget + side * ToRadians(34f);
			var sidePoint = new Vector3(
				me.x + (float)Math.Cos(sideAngle) * step,
				me.y + (float)Math.Sin(sideAngle) * step,
				me.z);

			ThrottledNavigate(sidePoint);
			safeDebugLog($"los recovery: reason={reason}, target={target.GUID}, dist={client.Player.GetDistance(target):F1}, sidestep={step:F1}");
			coordination.LogLosRecovery(reason, target, step);
			return true;
		}

		internal void NavigateCorpseRunGoal(Vector3 goal, string contextMessage)
		{
			if (client?.Player == null)
			{
				return;
			}

			var now = DateTime.UtcNow;
			var me = client.Player.Coordinates;

			if (corpseRunDetourPoint.Distance(Vector3.Zero) > 0.001f && now < corpseRunDetourUntil)
			{
				ThrottledNavigate(corpseRunDetourPoint);
				return;
			}

			if (corpseRunDetourPoint.Distance(Vector3.Zero) > 0.001f && now >= corpseRunDetourUntil)
			{
				corpseRunDetourPoint = Vector3.Zero;
			}

			if (corpseRunLastCheckAt == DateTime.MinValue)
			{
				corpseRunLastCheckAt = now;
				corpseRunLastPosition = me;
				ThrottledNavigate(goal);
				return;
			}

			if (now - corpseRunLastCheckAt >= CorpseRunStuckCheckInterval)
			{
				float moved = me.Distance(corpseRunLastPosition);
				if (moved < CorpseRunMinProgress)
				{
					corpseRunStagnantFor += now - corpseRunLastCheckAt;
				}
				else
				{
					corpseRunStagnantFor = TimeSpan.Zero;
				}

				corpseRunLastPosition = me;
				corpseRunLastCheckAt = now;
			}

			if (corpseRunStagnantFor >= CorpseRunStuckTimeout)
			{
				float angleToGoal = me.AngleBetween(goal);
				float sideRand = SFUtil.RandomGenerator.Next(0, 2) == 0 ? 1f : -1f;
				float detourAngle = angleToGoal + sideRand * ToRadians(55f);
				corpseRunDetourPoint = new Vector3(
					me.x + (float)Math.Cos(detourAngle) * CorpseRunDetourSideStep + (float)Math.Cos(angleToGoal) * CorpseRunDetourForwardStep,
					me.y + (float)Math.Sin(detourAngle) * CorpseRunDetourSideStep + (float)Math.Sin(angleToGoal) * CorpseRunDetourForwardStep,
					me.z);
				corpseRunDetourUntil = now + TimeSpan.FromSeconds(2.4);
				corpseRunStagnantFor = TimeSpan.Zero;
				safeDebugLog($"{contextMessage}, obstacle detected -> detour");
				ThrottledNavigate(corpseRunDetourPoint);
				return;
			}

			ThrottledNavigate(goal);
		}

		internal void ResetCorpseRunPathingState()
		{
			corpseRunLastPosition = Vector3.Zero;
			corpseRunLastCheckAt = DateTime.MinValue;
			corpseRunStagnantFor = TimeSpan.Zero;
			corpseRunDetourPoint = Vector3.Zero;
			corpseRunDetourUntil = DateTime.MinValue;
		}

		internal bool ProcessApproachPhaseNavigation(GameObject currentTarget, float distance, Vector3 targetPosition)
		{
			if (currentTarget == null || client?.Player == null)
			{
				return false;
			}

			if (IsDetourActive())
			{
				float distToDetour = client.Player.Coordinates.Distance(detourPoint);
				if (distToDetour <= DetourReachDistance
					|| DateTime.UtcNow - detourSince > DetourTimeout)
				{
					ClearDetour();
				}
				else
				{
					bool stuckDetour = IsStuck(distToDetour, detourPoint);
					if (!stuckDetour && wallEscapeTurnActive)
					{
						wallEscapeTurnActive = false;
					}

					if (stuckDetour)
					{
						if (wallEscapeTurnActive)
						{
							StopMovementOnly();
							if (WallEscapeRotationTick(currentTarget))
							{
								wallEscapeTurnActive = false;
								ResetStuckSlidingWindow();
								BeginDetour(currentTarget);
								if (IsDetourActive())
								{
									ThrottledNavigate(detourPoint);
									return true;
								}

								TryUnstuck();
							}

							return true;
						}

						BeginWallEscapeTurn();
						return true;
					}

					ThrottledNavigate(detourPoint);
					return true;
				}
			}

			bool stuck = IsStuck(distance, targetPosition);
			if (!stuck && wallEscapeTurnActive)
			{
				wallEscapeTurnActive = false;
			}

			if (stuck)
			{
				if (wallEscapeTurnActive)
				{
					StopMovementOnly();
					if (WallEscapeRotationTick(currentTarget))
					{
						wallEscapeTurnActive = false;
						ResetStuckSlidingWindow();
						BeginDetour(currentTarget);
						if (IsDetourActive())
						{
							ThrottledNavigate(detourPoint);
							return true;
						}

						TryUnstuck();
					}

					return true;
				}

				BeginWallEscapeTurn();
				return true;
			}

			ThrottledNavigate(targetPosition);
			return true;
		}

		internal bool IsDetourActive()
		{
			return detourPoint.Distance(Vector3.Zero) >= 0.001f;
		}

		internal void ClearDetour()
		{
			detourPoint = Vector3.Zero;
			detourSince = DateTime.MinValue;
			ResetStuckSlidingWindow();
		}

		private bool TryNavigateViaNavServer(Vector3 destination)
		{
			if (navClient == null || client.Player == null || client.Memory == null)
			{
				return false;
			}

			try
			{
				if (!navClient.EnsureConnected())
				{
					return false;
				}

				var playerPos = client.Player.Coordinates;
				if (playerPos.Distance(destination) <= NavFinalReachDistance)
				{
					navWaypoints.Clear();
					navWaypointIndex = 0;
					navPathDestination = destination;
					return false;
				}

				bool destinationChanged = navPathDestination.Distance(destination) > NavPathDestinationUpdateDistance;
				bool needPathRefresh = !navWaypoints.Any()
					|| navWaypointIndex >= navWaypoints.Count
					|| destinationChanged
					|| DateTime.UtcNow - lastNavPathRequestAt >= capCombatDelay(NavPathRequestInterval);
				if (needPathRefresh)
				{
					int mapId = client.Memory.ReadInt32(IntPtr.Zero + Offset.MapId);
					var fresh = navClient.GetPath(mapId, playerPos, destination);
					lastNavPathRequestAt = DateTime.UtcNow;
					navPathDestination = destination;
					if (fresh == null || fresh.Count == 0)
					{
						return false;
					}

					navWaypoints.Clear();
					navWaypoints.AddRange(fresh);
					navWaypointIndex = 0;
					safeDebugLog($"nav: path received, points={navWaypoints.Count}");
				}

				AdvanceWaypointIndex(playerPos);
				if (navWaypointIndex >= navWaypoints.Count)
				{
					return false;
				}

				var next = navWaypoints[navWaypointIndex];
				client.Navigate(next);
				return true;
			}
			catch (Exception ex)
			{
				safeDebugLog($"nav: navigate failed, {ex.Message}");
				return false;
			}
		}

		private void LogNavRoutingMode(bool usedNavServer)
		{
			var now = DateTime.UtcNow;
			bool changed = !lastNavRoutingViaServer.HasValue || lastNavRoutingViaServer.Value != usedNavServer;
			bool intervalElapsed = now - lastNavRoutingLogAt >= NavRoutingLogInterval;
			if (!changed && !intervalElapsed)
			{
				return;
			}

			lastNavRoutingViaServer = usedNavServer;
			lastNavRoutingLogAt = now;
			safeDebugLog(usedNavServer
				? "NAV_SERVER: ON, path waypoints (each step still uses client.Navigate/CTM)"
				: "NAV_SERVER: OFF or path empty, direct client.Navigate(CTM) to goal");
		}

		private void AdvanceWaypointIndex(Vector3 playerPos)
		{
			while (navWaypointIndex < navWaypoints.Count)
			{
				var waypoint = navWaypoints[navWaypointIndex];
				if (playerPos.Distance(waypoint) > NavWaypointReachDistance)
				{
					break;
				}

				navWaypointIndex++;
			}
		}

		private static float PlanarForwardProgress(Vector3 fromPos, Vector3 toPos, Vector3 goalPos)
		{
			float gx = goalPos.x - toPos.x;
			float gy = goalPos.y - toPos.y;
			float glen = (float)Math.Sqrt(gx * gx + gy * gy);
			if (glen < 0.001f)
			{
				return 0f;
			}

			gx /= glen;
			gy /= glen;
			float sx = toPos.x - fromPos.x;
			float sy = toPos.y - fromPos.y;
			return sx * gx + sy * gy;
		}

		private bool IsStuck(float distanceToGoal, Vector3 goalPosition)
		{
			var now = DateTime.UtcNow;
			var currentPosition = client.Player.Coordinates;

			if (lastPlayerPosition.Distance(Vector3.Zero) < 0.001f)
			{
				lastPlayerPosition = currentPosition;
				lastDistanceToTarget = distanceToGoal;
				stuckSince = DateTime.MinValue;
				lastStuckCheckAt = now;
				stagnantDuration = TimeSpan.Zero;
				return false;
			}

			if (lastStuckCheckAt != DateTime.MinValue && now - lastStuckCheckAt < StuckCheckInterval)
			{
				return false;
			}

			var elapsedSinceLastCheck = lastStuckCheckAt == DateTime.MinValue
				? StuckCheckInterval
				: now - lastStuckCheckAt;
			lastStuckCheckAt = now;

			bool distanceNotImproving = (lastDistanceToTarget - distanceToGoal) < MinProgressDistance;
			float stepLen = currentPosition.Distance(lastPlayerPosition);
			bool hardlyMoved = stepLen < MinProgressDistance;
			float forwardProgress = PlanarForwardProgress(lastPlayerPosition, currentPosition, goalPosition);
			bool wallSlide = stepLen >= MinMicroMotion && forwardProgress < MinForwardProgressPerCheck;

			lastDistanceToTarget = distanceToGoal;
			lastPlayerPosition = currentPosition;

			if ((distanceNotImproving && hardlyMoved) || wallSlide)
			{
				stagnantDuration += elapsedSinceLastCheck;
				if (stuckSince == DateTime.MinValue)
				{
					stuckSince = now;
				}

				return stagnantDuration >= StuckTimeout;
			}

			stuckSince = DateTime.MinValue;
			stagnantDuration = TimeSpan.Zero;
			return false;
		}

		private void TryUnstuck()
		{
			try
			{
				StopMovementOnly();
				client.ExecLua("JumpOrAscendStart()");
			}
			catch
			{
			}
		}

		private void ResetStuckSlidingWindow()
		{
			stagnantDuration = TimeSpan.Zero;
			stuckSince = DateTime.MinValue;
			lastStuckCheckAt = DateTime.MinValue;
			lastDistanceToTarget = float.MaxValue;
			lastPlayerPosition = Vector3.Zero;
		}

		private void BeginWallEscapeTurn()
		{
			StopMovementOnly();
			if (client?.Player == null)
			{
				return;
			}

			float cur = client.Player.Rotation;
			bool use180 = SFUtil.RandomGenerator.Next(0, 2) == 0;
			float deltaRad = use180
				? (float)Math.PI
				: (SFUtil.RandomGenerator.Next(0, 2) == 0 ? 1f : -1f) * ((float)Math.PI * 0.5f);
			wallEscapeTargetFacing = NormalizeAngle(cur + deltaRad);
			wallEscapeTurnActive = true;
		}

		private bool WallEscapeRotationTick(GameObject targetForFaceRef)
		{
			if (client.Player == null)
			{
				return true;
			}

			float current = client.Player.Rotation;
			float delta = NormalizeAngle(wallEscapeTargetFacing - current);
			float deltaDeg = Math.Abs(ToDegrees(delta));
			if (deltaDeg < UnstuckFacingDeadZoneDegrees)
			{
				return true;
			}

			float maxStep = ToRadians(UnstuckTurnStepDegrees);
			if (maxStep > Math.Abs(delta))
			{
				maxStep = Math.Abs(delta);
			}

			float step = Math.Sign(delta) * maxStep;
			float facingAngle = NormalizeAngle(current + step);
			long faceGuid = targetForFaceRef != null ? targetForFaceRef.GUID : 0L;
			var faceCoords = targetForFaceRef != null ? targetForFaceRef.Coordinates : client.Player.Coordinates;
			client.ControlInterface.remoteControl.CGPlayer_C__ClickToMove(
				client.Player.GetAddress(),
				ClickToMoveType.Face,
				ref faceGuid,
				ref faceCoords,
				facingAngle);

			return false;
		}

		private void BeginDetour(GameObject target)
		{
			if (target == null || client.Player == null)
			{
				return;
			}

			var playerPos = client.Player.Coordinates;
			var toTarget = target.Coordinates - playerPos;
			var planarLength = (float)Math.Sqrt(toTarget.x * toTarget.x + toTarget.y * toTarget.y);
			if (planarLength < 0.001f)
			{
				return;
			}

			var dir = new Vector3(toTarget.x / planarLength, toTarget.y / planarLength, 0f);
			var leftPerp = new Vector3(-dir.y, dir.x, 0f);

			float scale = 1f + (detourAttempts * 0.2f);
			if (scale > MaxDetourScale)
			{
				scale = MaxDetourScale;
			}

			float sideSign = detourAttempts % 2 == 0 ? 1f : -1f;
			float sideStep = BaseDetourSideStep * scale * (detourAttempts <= 2 ? 1.4f : 1f);
			float forwardStep = BaseDetourForwardStep * scale;
			if (detourAttempts <= 3)
			{
				forwardStep *= 0.28f;
			}

			detourPoint = playerPos + (leftPerp * (sideStep * sideSign)) + (dir * forwardStep);
			detourSince = DateTime.UtcNow;
			detourAttempts++;

			if (detourAttempts >= MaxDetourAttemptsBeforeDropTarget)
			{
				MarkTargetAsUnavailable(target.GUID);
				coordination.ResetTargetStateAfterDetourExhausted();
				return;
			}

			ResetStuckSlidingWindow();
		}

		private void TryNavigateToRecommendedHotspot()
		{
			if (client.Player == null)
			{
				return;
			}

			var now = DateTime.UtcNow;
			if (lastHotspotNavigateAt != DateTime.MinValue && now - lastHotspotNavigateAt < HotspotNavigateInterval)
			{
				return;
			}

			lastHotspotNavigateAt = now;

			int mapId = client.Memory.ReadInt32(IntPtr.Zero + Offset.MapId);
			int playerLevel = coordination.GetPlayerLevelForHotspotRouting();
			var me = client.Player.Coordinates;

			List<LevelingHotspot> eligible = LevelingHotspotCatalog.DefaultHotspots
				.Where(h => h.MapId == mapId)
				.Where(h => playerLevel >= h.MinLevel && playerLevel <= h.MaxLevel)
				.OrderBy(h => me.Distance(h.Position))
				.ToList();

			if (!eligible.Any())
			{
				return;
			}

			if (currentHotspot == null || !eligible.Contains(currentHotspot))
			{
				currentHotspot = eligible.First();
				hotspotStartedAt = now;
				safeDebugLog($"hotspot selected: {currentHotspot.Name} map={mapId} lvl={playerLevel}");
			}

			if (hotspotStartedAt != DateTime.MinValue && now - hotspotStartedAt > HotspotTimeout)
			{
				var next = eligible.FirstOrDefault(h => h.Name != currentHotspot.Name);
				if (next != null)
				{
					safeDebugLog($"hotspot timeout, switch {currentHotspot.Name} -> {next.Name}");
					currentHotspot = next;
					hotspotStartedAt = now;
				}
			}

			float dist = me.Distance(currentHotspot.Position);
			if (dist <= HotspotReachDistance)
			{
				safeDebugLog($"hotspot reached: {currentHotspot.Name}, dist={dist:F1}");
				currentHotspot = null;
				hotspotStartedAt = DateTime.MinValue;
				return;
			}

			ThrottledNavigate(currentHotspot.Position);
			safeDebugLog($"hotspot navigate: {currentHotspot.Name}, dist={dist:F1}");
		}

		private static float NormalizeAngle(float angle)
		{
			while (angle > Math.PI) angle -= (float)(2 * Math.PI);
			while (angle < -Math.PI) angle += (float)(2 * Math.PI);
			return angle;
		}

		private static float ToDegrees(float radians)
		{
			return radians * 180f / (float)Math.PI;
		}

		private static float ToRadians(float degrees)
		{
			return degrees * (float)Math.PI / 180f;
		}
	}
}
