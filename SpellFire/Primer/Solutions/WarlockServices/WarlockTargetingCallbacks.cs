using System;
using System.Collections.Generic;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Явные делегаты в координатор (без интерфейса на решении): таргетинг не ссылается на тип решения.
	/// </summary>
	internal readonly struct WarlockTargetingCallbacks
	{
		public readonly Action<string> SafeDebugLog;
		public readonly Func<GameObject, bool> IsAttackable;
		public readonly Func<List<GameObject>, Vector3> BuildRetreatPoint;
		public readonly Action MarkBanditFightUsedPanic;
		public readonly Action ResetTargetState;
		public readonly Func<string, int, int> ParseLuaInt;

		public WarlockTargetingCallbacks(
			Action<string> safeDebugLog,
			Func<GameObject, bool> isAttackable,
			Func<List<GameObject>, Vector3> buildRetreatPoint,
			Action markBanditFightUsedPanic,
			Action resetTargetState,
			Func<string, int, int> parseLuaInt)
		{
			SafeDebugLog = safeDebugLog ?? throw new ArgumentNullException(nameof(safeDebugLog));
			IsAttackable = isAttackable ?? throw new ArgumentNullException(nameof(isAttackable));
			BuildRetreatPoint = buildRetreatPoint ?? throw new ArgumentNullException(nameof(buildRetreatPoint));
			MarkBanditFightUsedPanic = markBanditFightUsedPanic ?? throw new ArgumentNullException(nameof(markBanditFightUsedPanic));
			ResetTargetState = resetTargetState ?? throw new ArgumentNullException(nameof(resetTargetState));
			ParseLuaInt = parseLuaInt ?? throw new ArgumentNullException(nameof(parseLuaInt));
		}
	}
}
