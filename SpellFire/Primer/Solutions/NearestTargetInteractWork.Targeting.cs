using System.Collections.Generic;
using SpellFire.Primer.Solutions.WarlockServices;
using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Подбор целей, паника от пачки и скоринг — делегирование в <see cref="WarlockTargetingService"/>.
	/// </summary>
	internal sealed partial class NearestTargetInteractWork
	{
		private GameObject FindNearestTarget() => _targeting.FindNearestTarget();

		private bool HandleCriticalHostileSituation() => _targeting.HandleCriticalHostileSituation();

		private int CountNearbyHostileUnits(float radius) => _targeting.CountNearbyHostileUnits(radius);

		private List<GameObject> GetNearbyHostileObjectsSortedByDistance(float radius, long excludeGuid) =>
			_targeting.GetNearbyHostileObjectsSortedByDistance(radius, excludeGuid);
	}
}
