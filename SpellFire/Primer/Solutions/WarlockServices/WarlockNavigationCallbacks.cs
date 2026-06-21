using System;
using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Явные делегаты в координатор (без интерфейса на решении): навигация остаётся самодостаточной по зависимостям.
	/// </summary>
	internal readonly struct WarlockNavigationCallbacks
	{
		public readonly Action<GameObject> ThrottledEnsureTargetSelected;
		public readonly Func<bool> IsCurrentTargetLineOfSightBlocked;
		public readonly Action<string, GameObject, float> LogLosRecovery;
		public readonly Action ResetTargetStateAfterDetourExhausted;
		public readonly Func<int> GetPlayerLevelForHotspotRouting;

		public WarlockNavigationCallbacks(
			Action<GameObject> throttledEnsureTargetSelected,
			Func<bool> isCurrentTargetLineOfSightBlocked,
			Action<string, GameObject, float> logLosRecovery,
			Action resetTargetStateAfterDetourExhausted,
			Func<int> getPlayerLevelForHotspotRouting)
		{
			ThrottledEnsureTargetSelected = throttledEnsureTargetSelected ?? throw new ArgumentNullException(nameof(throttledEnsureTargetSelected));
			IsCurrentTargetLineOfSightBlocked = isCurrentTargetLineOfSightBlocked ?? throw new ArgumentNullException(nameof(isCurrentTargetLineOfSightBlocked));
			LogLosRecovery = logLosRecovery ?? throw new ArgumentNullException(nameof(logLosRecovery));
			ResetTargetStateAfterDetourExhausted = resetTargetStateAfterDetourExhausted ?? throw new ArgumentNullException(nameof(resetTargetStateAfterDetourExhausted));
			GetPlayerLevelForHotspotRouting = getPlayerLevelForHotspotRouting ?? throw new ArgumentNullException(nameof(getPlayerLevelForHotspotRouting));
		}
	}
}
