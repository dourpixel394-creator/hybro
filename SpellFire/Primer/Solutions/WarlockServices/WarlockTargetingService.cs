using System;
using System.Collections.Generic;
using System.Linq;
using SpellFire.Primer.Solutions;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	internal sealed class TargetCombatWorthCacheEntry
	{
		public bool IsWorthwhile { get; set; }
		public int TargetLevel { get; set; }
		public DateTime ExpiresAtUtc { get; set; }
	}

	internal sealed class TargetCandidate
	{
		public GameObject Object { get; set; }
		public float Distance { get; set; }
		public bool IsThreatToPlayer { get; set; }
		public bool IsThreatToPet { get; set; }
	}

	/// <summary>
	/// Подбор целей, кэш worthwhile/уровня, паника от пачки, снимок learning по цели.
	/// </summary>
	internal sealed class WarlockTargetingService
	{
		private static readonly TimeSpan TargetCombatWorthCacheTtl = TimeSpan.FromSeconds(6);
		private const int MaxTargetLevelDeltaAbovePlayer = 2;
		private const int HopelessTargetMinFights = 6;
		private const int HopelessTargetMinDeaths = 5;
		private const int HopelessTargetRecentLossStreak = 6;
		private const int CriticalHostileCountThreshold = 2;
		private const float CriticalHostileDetectRadius = 12f;
		private const float CriticalRetreatDistance = 14f;
		private static readonly TimeSpan PanicModeDuration = TimeSpan.FromSeconds(12);
		private const int ThreatCandidatesScanLimit = 16;
		private const int NormalCandidatesScanLimit = 28;

		private readonly Client client;
		private readonly WarlockNavigationService navigation;
		private readonly Dictionary<int, NearestTargetInteractWork.TargetLearningStats> targetLearningByEntry;
		private readonly HashSet<int> dangerousCastSpellIdsMerged;
		private readonly WarlockTargetingCallbacks coordination;

		private long currentTargetGuid;
		private long learningLastTargetGuid;
		private int learningLastTargetHealth = -1;
		private int learningLastTargetEntryId;
		private readonly Dictionary<long, TargetCombatWorthCacheEntry> targetCombatWorthCache =
			new Dictionary<long, TargetCombatWorthCacheEntry>();
		private DateTime panicModeUntil = DateTime.MinValue;
		private Vector3 panicRetreatPoint = Vector3.Zero;

		public WarlockTargetingService(
			Client client,
			WarlockNavigationService navigation,
			Dictionary<int, NearestTargetInteractWork.TargetLearningStats> targetLearningByEntry,
			HashSet<int> dangerousCastSpellIdsMerged,
			WarlockTargetingCallbacks coordination)
		{
			this.client = client;
			this.navigation = navigation;
			this.targetLearningByEntry = targetLearningByEntry;
			this.dangerousCastSpellIdsMerged = dangerousCastSpellIdsMerged;
			this.coordination = coordination;
		}

		/// <summary>Канал = всегда опасно; иначе whitelisting по spell id (casting).</summary>
		internal bool IsBanditDangerousEnemyCast(GameObject target)
		{
			if (target == null)
			{
				return false;
			}

			if (target.ChannelSpellId != 0)
			{
				return true;
			}

			int c = (int)target.CastingSpellId;
			if (c == 0)
			{
				return false;
			}

			return dangerousCastSpellIdsMerged != null && dangerousCastSpellIdsMerged.Contains(c);
		}

		internal long CurrentTargetGuid
		{
			get => currentTargetGuid;
			set => currentTargetGuid = value;
		}

		internal long LearningLastTargetGuid
		{
			get => learningLastTargetGuid;
			set => learningLastTargetGuid = value;
		}

		internal int LearningLastTargetHealth
		{
			get => learningLastTargetHealth;
			set => learningLastTargetHealth = value;
		}

		internal int LearningLastTargetEntryId
		{
			get => learningLastTargetEntryId;
			set => learningLastTargetEntryId = value;
		}

		internal void ClearLearningSnapshot()
		{
			learningLastTargetGuid = 0;
			learningLastTargetHealth = -1;
			learningLastTargetEntryId = 0;
		}

		internal void RecordLearningSnapshot(GameObject currentTarget)
		{
			if (currentTarget == null)
			{
				return;
			}

			learningLastTargetGuid = currentTarget.GUID;
			learningLastTargetHealth = currentTarget.Health;
			learningLastTargetEntryId = (int)currentTarget.EntryID;
		}

		internal void ClearCurrentTargetGuid()
		{
			currentTargetGuid = 0;
		}

		/// <summary>Основная точка входа: ближайшая подходящая цель с учётом угроз, квест-фарма и worthwhile.</summary>
		public GameObject FindNearestTarget()
		{
			var player = client.Player;
			navigation.CleanupIgnoredTargets();
			CleanupTargetCombatWorthCache();
			long playerGuid = player.GUID;
			var playerPos = player.Coordinates;

			var candidates = client.ObjectManager
				.Where(obj => obj != null)
				.Where(obj => obj.Type == GameObjectType.Unit)
				.Where(obj => obj.Health > 0)
				.Where(obj => !navigation.IsTargetTemporarilyIgnored(obj.GUID))
				.Where(coordination.IsAttackable)
				.Select(obj => new TargetCandidate
				{
					Object = obj,
					Distance = playerPos.Distance(obj.Coordinates),
					IsThreatToPlayer = IsThreatToPlayer(obj, playerGuid),
					IsThreatToPet = IsThreatToPet(obj, player)
				})
				.Where(c => c.Distance <= navigation.AdaptiveTargetDistance)
				.ToList();
			if (!candidates.Any())
			{
				return null;
			}

			var threatTarget = SelectBestThreatTarget(
				candidates.Where(c => c.IsThreatToPlayer),
				ThreatCandidatesScanLimit);
			if (threatTarget != null)
			{
				return threatTarget;
			}

			var petThreatTarget = SelectBestThreatTarget(
				candidates.Where(c => c.IsThreatToPet),
				ThreatCandidatesScanLimit);
			if (petThreatTarget != null)
			{
				coordination.SafeDebugLog($"pet-protection target: {petThreatTarget.GUID}");
				return petThreatTarget;
			}

			var farmPick = candidates;

			if (!farmPick.Any())
			{
				return null;
			}

			return SelectBestWorthwhileTarget(farmPick, NormalCandidatesScanLimit);
		}

		internal bool HandleCriticalHostileSituation()
		{
			if (client.Player == null || client.ObjectManager == null)
			{
				return false;
			}

			long playerGuid = client.Player.GUID;
			var nearbyHostiles = client.ObjectManager
				.Where(obj => obj != null)
				.Where(obj => obj.Type == GameObjectType.Unit)
				.Where(obj => obj.Health > 0)
				.Where(coordination.IsAttackable)
				.Where(obj => client.Player.GetDistance(obj) <= CriticalHostileDetectRadius)
				.Where(obj => obj.TargetGUID == playerGuid || obj.IsInCombat())
				.ToList();

			int nearbyHostileCount = nearbyHostiles.Count;
			bool panicActive = panicModeUntil > DateTime.UtcNow;
			if (!panicActive && nearbyHostileCount <= CriticalHostileCountThreshold)
			{
				return false;
			}

			if (!panicActive)
			{
				coordination.MarkBanditFightUsedPanic();
				panicModeUntil = DateTime.UtcNow + PanicModeDuration;
				panicRetreatPoint = coordination.BuildRetreatPoint(nearbyHostiles);
				coordination.SafeDebugLog($"critical-pack: hostiles={nearbyHostileCount}, panic start");
				navigation.StopMovementOnly();
				client.ExecLua("SpellStopCasting()");

				if (currentTargetGuid != 0)
				{
					navigation.MarkTargetAsUnavailable(currentTargetGuid);
				}

				coordination.ResetTargetState();
			}

			if (nearbyHostileCount <= CriticalHostileCountThreshold && panicModeUntil <= DateTime.UtcNow)
			{
				coordination.SafeDebugLog($"critical-pack: safe again, hostiles={nearbyHostileCount}, panic end");
				panicRetreatPoint = Vector3.Zero;
				return false;
			}

			if (panicRetreatPoint.Distance(Vector3.Zero) < 0.001f)
			{
				panicRetreatPoint = coordination.BuildRetreatPoint(nearbyHostiles);
			}

			navigation.ThrottledNavigate(panicRetreatPoint);
			return true;
		}

		internal int CountNearbyHostileUnits(float radius)
		{
			if (client?.Player == null || client.ObjectManager == null)
			{
				return 0;
			}

			int n = 0;
			foreach (var obj in client.ObjectManager)
			{
				if (obj == null || obj.Type != GameObjectType.Unit || obj.Health <= 0)
				{
					continue;
				}

				if (!coordination.IsAttackable(obj))
				{
					continue;
				}

				if (client.Player.GetDistance(obj) <= radius)
				{
					n++;
				}
			}

			return n;
		}

		internal List<GameObject> GetNearbyHostileObjectsSortedByDistance(float radius, long excludeGuid)
		{
			var list = new List<GameObject>();
			if (client?.Player == null || client.ObjectManager == null)
			{
				return list;
			}

			var p = client.Player;
			foreach (var obj in client.ObjectManager)
			{
				if (obj == null || obj.Type != GameObjectType.Unit || obj.Health <= 0)
				{
					continue;
				}

				if (obj.GUID == excludeGuid)
				{
					continue;
				}

				if (!coordination.IsAttackable(obj))
				{
					continue;
				}

				if (p.GetDistance(obj) > radius)
				{
					continue;
				}

				list.Add(obj);
			}

			return list.OrderBy(o => p.GetDistance(o)).ToList();
		}

		internal int ComputeTargetDangerPriority(TargetCandidate candidate)
		{
			if (candidate?.Object == null || client?.Player == null)
			{
				return int.MinValue;
			}

			var obj = candidate.Object;
			int score = 0;
			if (candidate.IsThreatToPlayer)
			{
				score += 1000;
			}

			if (obj.IsInCombat())
			{
				score += 130;
			}

			if (obj.TargetGUID == client.Player.GUID)
			{
				score += 240;
			}

			if (IsBanditDangerousEnemyCast(obj))
			{
				score += 210;
			}

			if (candidate.Distance <= 8f)
			{
				score += 90;
			}

			int cachedLevel = GetCachedTargetLevel(obj);
			if (cachedLevel > 0)
			{
				score += Math.Min(300, cachedLevel * 4);
			}

			int entry = (int)obj.EntryID;
			if (entry > 0
				&& targetLearningByEntry.TryGetValue(entry, out var stats)
				&& stats != null
				&& stats.Fights >= 2
				&& stats.AvgIncomingDps > 1.4)
			{
				score += 80;
			}

			return score;
		}

		internal bool IsWorthwhileCombatTarget(GameObject obj)
		{
			if (obj == null || client.Player == null)
			{
				return false;
			}

			if (targetCombatWorthCache.TryGetValue(obj.GUID, out var cached)
				&& cached.ExpiresAtUtc > DateTime.UtcNow)
			{
				return cached.IsWorthwhile;
			}

			bool isWorthwhile = true;
			int targetLevel = -1;
			int targetEntry = (int)obj.EntryID;
			try
			{
				if (IsHopelessTargetByLearning(targetEntry))
				{
					coordination.SafeDebugLog($"target filtered by learning: guid={obj.GUID}, entry={targetEntry}, reason=hopeless_death_streak");
					isWorthwhile = false;
				}

				long previousTargetGuid = client.Player.TargetGUID;
				if (previousTargetGuid != obj.GUID)
				{
					client.ControlInterface.remoteControl.SelectUnit(obj.GUID);
				}

				targetLevel = coordination.ParseLuaInt(client.ExecLuaAndGetResult("sf_targetLevel = UnitLevel('target') or -1", "sf_targetLevel"), -1);
				int targetTrivial = coordination.ParseLuaInt(client.ExecLuaAndGetResult("sf_targetTrivial = UnitIsTrivial('target') and 1 or 0", "sf_targetTrivial"), 0);
				int playerLevel = coordination.ParseLuaInt(client.ExecLuaAndGetResult("sf_playerLevel = UnitLevel('player') or 1", "sf_playerLevel"), 1);

				bool givesXp = targetTrivial == 0 && targetLevel > 0;
				bool tooHighLevel = targetLevel > playerLevel + MaxTargetLevelDeltaAbovePlayer;
				isWorthwhile = isWorthwhile && givesXp && !tooHighLevel;

				if (!isWorthwhile)
				{
					coordination.SafeDebugLog($"target filtered by level/xp: guid={obj.GUID}, playerLvl={playerLevel}, targetLvl={targetLevel}, trivial={targetTrivial}");
				}

				if (previousTargetGuid != obj.GUID)
				{
					if (previousTargetGuid != 0)
					{
						client.ControlInterface.remoteControl.SelectUnit(previousTargetGuid);
					}
					else
					{
						client.ExecLua("ClearTarget()");
					}
				}
			}
			catch (Exception ex)
			{
				coordination.SafeDebugLog($"target worth check error for {obj.GUID}: {ex.Message}");
				isWorthwhile = true;
			}

			targetCombatWorthCache[obj.GUID] = new TargetCombatWorthCacheEntry
			{
				IsWorthwhile = isWorthwhile,
				TargetLevel = targetLevel,
				ExpiresAtUtc = DateTime.UtcNow + TargetCombatWorthCacheTtl
			};

			return isWorthwhile;
		}

		internal bool IsHopelessTargetByLearning(int entryId)
		{
			if (entryId <= 0 || !targetLearningByEntry.TryGetValue(entryId, out var stats) || stats == null)
			{
				return false;
			}

			if (stats.Fights < HopelessTargetMinFights || stats.Deaths < HopelessTargetMinDeaths || stats.Kills > 0)
			{
				return false;
			}

			int recentLosses = 0;
			var outcomes = stats.Outcomes.ToArray();
			for (int i = outcomes.Length - 1; i >= 0; i--)
			{
				if (outcomes[i])
				{
					break;
				}

				recentLosses++;
				if (recentLosses >= HopelessTargetRecentLossStreak)
				{
					return true;
				}
			}

			return false;
		}

		internal static int ComputeEntryLossStreak(NearestTargetInteractWork.TargetLearningStats stats)
		{
			if (stats?.Outcomes == null || stats.Outcomes.Count == 0)
			{
				return 0;
			}

			int streak = 0;
			var arr = stats.Outcomes.ToArray();
			for (int i = arr.Length - 1; i >= 0; i--)
			{
				if (arr[i])
				{
					break;
				}

				streak++;
			}

			return streak;
		}

		internal static bool IsThreatToPlayer(GameObject obj, long playerGuid)
		{
			if (obj == null || playerGuid == 0)
			{
				return false;
			}

			return obj.TargetGUID == playerGuid && obj.IsInCombat();
		}

		internal static bool IsThreatToPet(GameObject obj, GameObject player)
		{
			if (obj == null || player == null)
			{
				return false;
			}

			long petGuid = player.SummonedGuid;
			if (petGuid == 0)
			{
				return false;
			}

			return obj.TargetGUID == petGuid && obj.IsInCombat();
		}

		internal bool TryGetFreshTargetWorthCache(long guid, out TargetCombatWorthCacheEntry cached)
		{
			if (targetCombatWorthCache.TryGetValue(guid, out cached)
				&& cached.ExpiresAtUtc > DateTime.UtcNow)
			{
				return true;
			}

			cached = null;
			return false;
		}

		internal int GetCachedTargetLevel(GameObject obj)
		{
			if (obj == null)
			{
				return -1;
			}

			return targetCombatWorthCache.TryGetValue(obj.GUID, out var cached)
				? cached.TargetLevel
				: -1;
		}

		private void CleanupTargetCombatWorthCache()
		{
			if (!targetCombatWorthCache.Any())
			{
				return;
			}

			var now = DateTime.UtcNow;
			var expired = targetCombatWorthCache
				.Where(pair => pair.Value.ExpiresAtUtc <= now)
				.Select(pair => pair.Key)
				.ToList();

			foreach (var guid in expired)
			{
				targetCombatWorthCache.Remove(guid);
			}
		}

		private GameObject SelectBestWorthwhileTarget(IEnumerable<TargetCandidate> candidates, int scanLimit)
		{
			var ordered = candidates
				.OrderBy(c => c.Distance)
				.ThenBy(c => c.Object.GUID)
				.ToList();
			if (!ordered.Any())
			{
				return null;
			}

			var toScan = ordered.Take(Math.Max(1, scanLimit)).ToList();
			var worthwhile = new List<TargetCandidate>();

			foreach (var candidate in toScan)
			{
				if (TryGetFreshTargetWorthCache(candidate.Object.GUID, out var cached))
				{
					if (cached.IsWorthwhile)
					{
						worthwhile.Add(candidate);
					}

					continue;
				}

				if (IsWorthwhileCombatTarget(candidate.Object))
				{
					worthwhile.Add(candidate);
				}
			}

			return worthwhile
				.OrderByDescending(c => ComputeTargetDangerPriority(c))
				.ThenByDescending(c => GetCachedTargetLevel(c.Object))
				.ThenBy(c => c.Distance)
				.ThenBy(c => c.Object.GUID)
				.Select(c => c.Object)
				.FirstOrDefault();
		}

		private GameObject SelectBestThreatTarget(IEnumerable<TargetCandidate> candidates, int scanLimit)
		{
			var orderedThreats = candidates
				.OrderBy(c => c.Distance)
				.ThenBy(c => c.Object.GUID)
				.Take(Math.Max(1, scanLimit))
				.ToList();
			if (!orderedThreats.Any())
			{
				return null;
			}

			return orderedThreats
				.OrderByDescending(c => ComputeTargetDangerPriority(c))
				.ThenByDescending(c => GetCachedTargetLevel(c.Object))
				.ThenBy(c => c.Distance)
				.ThenBy(c => c.Object.GUID)
				.Select(c => c.Object)
				.FirstOrDefault();
		}
	}
}
