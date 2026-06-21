using System;
using System.Collections.Generic;
using System.Linq;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Кэш последних кастов DoT по цели + очистка и проверки для ротации варлока.
	/// </summary>
	internal sealed class WarlockRotationDotTracker
	{
		private static readonly TimeSpan DotRecastCooldown = TimeSpan.FromSeconds(12);
		private static readonly TimeSpan DotCacheTtl = TimeSpan.FromMinutes(2);

		internal readonly Dictionary<long, DateTime> LastCoaAtByTarget = new Dictionary<long, DateTime>();
		internal readonly Dictionary<long, DateTime> LastCorruptionAtByTarget = new Dictionary<long, DateTime>();
		internal readonly Dictionary<long, DateTime> LastImmolateAtByTarget = new Dictionary<long, DateTime>();

		internal static bool CanRecast(Dictionary<long, DateTime> cache, long targetGuid, DateTime now)
		{
			if (targetGuid == 0)
			{
				return false;
			}

			if (!cache.TryGetValue(targetGuid, out var lastCastAt))
			{
				return true;
			}

			return now - lastCastAt >= DotRecastCooldown;
		}

		internal static bool IsDotFading(
			long targetGuid,
			Dictionary<long, DateTime> lastCastByTarget,
			int durationSec,
			DateTime now,
			double urgencyWindowSec)
		{
			if (targetGuid == 0 || !lastCastByTarget.TryGetValue(targetGuid, out var t))
			{
				return false;
			}

			double rem = durationSec - (now - t).TotalSeconds;
			return rem > -1.5 && rem <= urgencyWindowSec;
		}

		internal void CleanupCaches(DateTime now)
		{
			CleanupOne(LastCoaAtByTarget, now);
			CleanupOne(LastCorruptionAtByTarget, now);
			CleanupOne(LastImmolateAtByTarget, now);
		}

		private static void CleanupOne(Dictionary<long, DateTime> cache, DateTime now)
		{
			if (cache.Count == 0)
			{
				return;
			}

			var expired = cache
				.Where(x => now - x.Value >= DotCacheTtl)
				.Select(x => x.Key)
				.ToList();
			foreach (var guid in expired)
			{
				cache.Remove(guid);
			}
		}
	}
}
