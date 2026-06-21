using System;
using System.Collections.Generic;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Централизованный планировщик «человечных» задержек между действиями (throttle по ключу).
	/// </summary>
	internal sealed class ActionScheduler
	{
		private readonly Dictionary<string, DateTime> nextAllowedAt = new Dictionary<string, DateTime>();

		public bool CanRun(string actionKey, TimeSpan baseCooldown, int jitterMs)
		{
			var now = DateTime.UtcNow;
			if (nextAllowedAt.TryGetValue(actionKey, out var nextAt) && now < nextAt)
			{
				return false;
			}

			var clampedJitterMs = Math.Max(0, jitterMs);
			var jitter = clampedJitterMs == 0
				? TimeSpan.Zero
				: TimeSpan.FromMilliseconds(SFUtil.RandomGenerator.Next(-clampedJitterMs, clampedJitterMs + 1));
			var nextDelay = baseCooldown + jitter;
			if (nextDelay < TimeSpan.Zero)
			{
				nextDelay = TimeSpan.Zero;
			}

			nextAllowedAt[actionKey] = now + nextDelay;
			return true;
		}

		public void Reset()
		{
			nextAllowedAt.Clear();
		}
	}
}
