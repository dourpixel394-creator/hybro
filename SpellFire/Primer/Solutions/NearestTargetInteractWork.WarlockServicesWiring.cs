using System;
using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Точки интеграции сервисов с координатором без интерфейсов «Shell» на решении.
	/// </summary>
	internal sealed partial class NearestTargetInteractWork
	{
		private void LogNavigationLosRecovery(string reason, GameObject target, float step)
		{
			if (target == null)
			{
				return;
			}

			LearningTelemetry.Log("los_recovery", o =>
			{
				o["reason"] = reason;
				o["target"] = target.GUID;
				o["entry"] = (int)target.EntryID;
				o["dist"] = Math.Round(client.Player.GetDistance(target), 2);
				o["step"] = Math.Round(step, 2);
				o["state"] = combatState.ToString().ToLowerInvariant();
				o["mode"] = _warlockLearning.CombatLearningMode.ToString().ToLowerInvariant();
			});
		}
	}
}
