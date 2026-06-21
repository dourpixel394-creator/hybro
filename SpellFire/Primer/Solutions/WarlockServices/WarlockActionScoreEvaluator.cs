using System;
using System.Collections.Generic;
using SpellFire.Primer;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>Входные данные для <see cref="WarlockActionScoreEvaluator.Build"/> (без доступа к private Work).</summary>
	internal readonly struct WarlockScoreBuildInput
	{
		public readonly bool ShortTtk;
		public readonly NearestTargetInteractWork.TargetLearningStats TargetStats;
		public readonly GameObject Target;
		public readonly DateTime Now;
		public readonly NearestTargetInteractWork.CombatState CombatState;
		public readonly NearestTargetInteractWork.CombatLearningMode CombatLearningMode;
		public readonly WarlockCombatLearningConfig Ml;
		public readonly WarlockRotationDotTracker Dots;
		public readonly Client Client;
		public readonly Func<int> CountNearbyHostileUnits18;
		public readonly Func<GameObject, GameObject, string[], bool> HasAnyAura;

		public WarlockScoreBuildInput(
			bool shortTtk,
			NearestTargetInteractWork.TargetLearningStats targetStats,
			GameObject target,
			DateTime now,
			NearestTargetInteractWork.CombatState combatState,
			NearestTargetInteractWork.CombatLearningMode combatLearningMode,
			WarlockCombatLearningConfig ml,
			WarlockRotationDotTracker dots,
			Client client,
			Func<int> countNearbyHostileUnits18,
			Func<GameObject, GameObject, string[], bool> hasAnyAura)
		{
			ShortTtk = shortTtk;
			TargetStats = targetStats;
			Target = target;
			Now = now;
			CombatState = combatState;
			CombatLearningMode = combatLearningMode;
			Ml = ml;
			Dots = dots;
			Client = client;
			CountNearbyHostileUnits18 = countNearbyHostileUnits18;
			HasAnyAura = hasAnyAura;
		}
	}

	/// <summary>Итоговые очки действий Warlock для текущего тика (state, mode, TTK, per-entry).</summary>
	internal readonly struct WarlockScoreBundle
	{
		public readonly int Fear;
		public readonly int Cow;
		public readonly int LifeTap;
		public readonly int Coa;
		public readonly int Corruption;
		public readonly int Immolate;
		public readonly int ShadowBolt;

		public WarlockScoreBundle(int fear, int cow, int lifeTap, int coa, int corruption, int immolate, int shadowBolt)
		{
			Fear = fear;
			Cow = cow;
			LifeTap = lifeTap;
			Coa = coa;
			Corruption = corruption;
			Immolate = immolate;
			ShadowBolt = shadowBolt;
		}
	}

	/// <summary>Чистая логика scoring для ротации варлока (без бандита и без кастов).</summary>
	internal static class WarlockActionScoreEvaluator
	{
		private const int WarlockScoreBaseFear = 100;
		private const int WarlockScoreBaseCow = 65;
		private const int WarlockScoreBaseLifeTap = 50;
		private const int WarlockScoreBaseCoa = 70;
		private const int WarlockScoreBaseCorruption = 72;
		private const int WarlockScoreBaseImmolate = 64;
		private const int WarlockScoreBaseShadowBolt = 50;
		private const int WarlockScoreBonusShadowBoltShortTtk = 38;
		private const int WarlockScorePenDotShortTtkCoa = 7;
		private const int WarlockScorePenDotShortTtkCorruption = 7;
		private const int WarlockScorePenDotShortTtkImmolate = 9;
		private const int WarlockExecuteHpThresholdSafe = 14;
		private const int WarlockExecuteHpThresholdNormal = 18;
		private const int WarlockExecuteHpThresholdAggressive = 24;
		private const int WarlockScoreBonusShadowBoltExecute = 26;
		private const int WarlockScorePenDotExecute = 16;
		private const int WarlockScorePenLifeTapExecute = 24;
		private const int WarlockScoreDeltaFearEmergency = 32;
		private const int WarlockScoreDeltaCowEmergency = 22;
		private const int WarlockScoreDeltaLifeTapEmergency = -16;
		private const int WarlockScoreDeltaShadowBoltEmergency = -10;
		private const int WarlockScoreDeltaDotsEmergency = -5;
		private const int WarlockScoreDeltaSustainCoa = 6;
		private const int WarlockScoreDeltaSustainCorruption = 6;
		private const int WarlockScoreDeltaSustainImmolate = 5;
		private const int WarlockScoreDeltaSustainShadowBolt = -4;
		private const int WarlockScoreDeltaApproachShadowBolt = 12;
		private const int WarlockScoreDeltaApproachDots = -4;
		private const int WarlockScoreDeltaModeSafeFear = 6;
		private const int WarlockScoreDeltaModeSafeCow = 5;
		private const int WarlockScoreDeltaModeSafeLifeTap = -7;
		private const int WarlockScoreDeltaModeSafeDots = 3;
		private const int WarlockScoreDeltaModeSafeShadowBolt = -4;
		private const int WarlockScoreDeltaModeAggroShadowBolt = 9;
		private const int WarlockScoreDeltaModeAggroLifeTap = 5;
		private const int WarlockScoreDeltaModeAggroFear = -6;
		private const int WarlockScoreDeltaModeAggroDots = -3;
		private const double WarlockScoreCastFailSoft = 0.12;
		private const double WarlockScoreCastFailSpan = 0.38;
		private const int WarlockScoreMaxBonusShadowBoltFromCastFail = 22;
		private const int WarlockScoreMaxPenDotFromCastFail = 12;
		private const double WarlockScoreIncomingDpsSoft = 1.4;
		private const double WarlockScoreIncomingDpsSpan = 3.6;
		private const int WarlockScoreMaxDeltaFearFromIncoming = 20;
		private const int WarlockScoreMaxDeltaCowFromIncoming = 12;
		private const int WarlockScoreMaxDeltaLifeTapPenFromIncoming = 16;
		private const int WarlockScoreMin = 1;
		private const int WarlockScoreMax = 200;

		internal static int GetExecuteHpThreshold(NearestTargetInteractWork.CombatLearningMode mode)
		{
			switch (mode)
			{
				case NearestTargetInteractWork.CombatLearningMode.Safe:
					return WarlockExecuteHpThresholdSafe;
				case NearestTargetInteractWork.CombatLearningMode.Aggressive:
					return WarlockExecuteHpThresholdAggressive;
				default:
					return WarlockExecuteHpThresholdNormal;
			}
		}

		internal static WarlockScoreBundle Build(in WarlockScoreBuildInput input)
		{
			int f = WarlockScoreBaseFear;
			int cow = WarlockScoreBaseCow;
			int lt = WarlockScoreBaseLifeTap;
			int coa = WarlockScoreBaseCoa;
			int cor = WarlockScoreBaseCorruption;
			int immo = WarlockScoreBaseImmolate;
			int sb = WarlockScoreBaseShadowBolt;

			switch (input.CombatState)
			{
				case NearestTargetInteractWork.CombatState.Emergency:
					f += WarlockScoreDeltaFearEmergency;
					cow += WarlockScoreDeltaCowEmergency;
					lt += WarlockScoreDeltaLifeTapEmergency;
					sb += WarlockScoreDeltaShadowBoltEmergency;
					coa += WarlockScoreDeltaDotsEmergency;
					cor += WarlockScoreDeltaDotsEmergency;
					immo += WarlockScoreDeltaDotsEmergency;
					break;
				case NearestTargetInteractWork.CombatState.Sustain:
					coa += WarlockScoreDeltaSustainCoa;
					cor += WarlockScoreDeltaSustainCorruption;
					immo += WarlockScoreDeltaSustainImmolate;
					sb += WarlockScoreDeltaSustainShadowBolt;
					break;
				case NearestTargetInteractWork.CombatState.Approach:
					sb += WarlockScoreDeltaApproachShadowBolt;
					coa += WarlockScoreDeltaApproachDots;
					cor += WarlockScoreDeltaApproachDots;
					immo += WarlockScoreDeltaApproachDots;
					break;
				case NearestTargetInteractWork.CombatState.Burst:
					sb += 16;
					coa -= 3;
					cor -= 3;
					immo -= 4;
					break;
			}

			switch (input.CombatLearningMode)
			{
				case NearestTargetInteractWork.CombatLearningMode.Safe:
					f += WarlockScoreDeltaModeSafeFear;
					cow += WarlockScoreDeltaModeSafeCow;
					lt += WarlockScoreDeltaModeSafeLifeTap;
					coa += WarlockScoreDeltaModeSafeDots;
					cor += WarlockScoreDeltaModeSafeDots;
					immo += WarlockScoreDeltaModeSafeDots;
					sb += WarlockScoreDeltaModeSafeShadowBolt;
					break;
				case NearestTargetInteractWork.CombatLearningMode.Aggressive:
					sb += WarlockScoreDeltaModeAggroShadowBolt;
					lt += WarlockScoreDeltaModeAggroLifeTap;
					f += WarlockScoreDeltaModeAggroFear;
					coa += WarlockScoreDeltaModeAggroDots;
					cor += WarlockScoreDeltaModeAggroDots;
					immo += WarlockScoreDeltaModeAggroDots;
					break;
			}

			if (input.ShortTtk)
			{
				sb += WarlockScoreBonusShadowBoltShortTtk;
				coa -= WarlockScorePenDotShortTtkCoa;
				cor -= WarlockScorePenDotShortTtkCorruption;
				immo -= WarlockScorePenDotShortTtkImmolate;
			}

			int executeHpThreshold = GetExecuteHpThreshold(input.CombatLearningMode);
			GameObject target = input.Target;
			bool executeWindow = target != null
				&& target.HealthPct > 0
				&& target.HealthPct <= executeHpThreshold;
			if (executeWindow)
			{
				sb += WarlockScoreBonusShadowBoltExecute;
				coa -= WarlockScorePenDotExecute;
				cor -= WarlockScorePenDotExecute;
				immo -= WarlockScorePenDotExecute;
				lt -= WarlockScorePenLifeTapExecute;
			}

			NearestTargetInteractWork.TargetLearningStats targetStats = input.TargetStats;
			if (targetStats != null)
			{
				double cfr = targetStats.CastAttempts > 0
					? (double)targetStats.CastFails / targetStats.CastAttempts
					: targetStats.CastFailRate;
				if (cfr > WarlockScoreCastFailSoft && targetStats.CastAttempts >= 4)
				{
					double t = Math.Min(1, (cfr - WarlockScoreCastFailSoft) / WarlockScoreCastFailSpan);
					int sbAdd = (int)(WarlockScoreMaxBonusShadowBoltFromCastFail * t);
					int dotPen = (int)(WarlockScoreMaxPenDotFromCastFail * t);
					sb += sbAdd;
					coa -= dotPen;
					cor -= dotPen;
					immo -= dotPen;
				}

				double dps = targetStats.AvgIncomingDps;
				if (dps > WarlockScoreIncomingDpsSoft && targetStats.Fights >= 2)
				{
					double t = Math.Min(1, (dps - WarlockScoreIncomingDpsSoft) / WarlockScoreIncomingDpsSpan);
					f += (int)(WarlockScoreMaxDeltaFearFromIncoming * t);
					cow += (int)(WarlockScoreMaxDeltaCowFromIncoming * t);
					lt -= (int)(WarlockScoreMaxDeltaLifeTapPenFromIncoming * t);
				}
			}

			ApplyDotUrgencyPackAndMana(
				ref f,
				ref cow,
				ref lt,
				ref coa,
				ref cor,
				ref immo,
				ref sb,
				in input);

			return new WarlockScoreBundle(
				ClampWarlockScore(f),
				ClampWarlockScore(cow),
				ClampWarlockScore(lt),
				ClampWarlockScore(coa),
				ClampWarlockScore(cor),
				ClampWarlockScore(immo),
				ClampWarlockScore(sb));
		}

		private static void ApplyDotUrgencyPackAndMana(
			ref int f,
			ref int cow,
			ref int lt,
			ref int coa,
			ref int cor,
			ref int immo,
			ref int sb,
			in WarlockScoreBuildInput input)
		{
			GameObject target = input.Target;
			Client client = input.Client;
			if (target == null || client?.Player == null)
			{
				return;
			}

			DateTime now = input.Now;
			WarlockCombatLearningConfig ml = input.Ml;
			WarlockRotationDotTracker dots = input.Dots;
			long g = target.GUID;
			int b = ml.DotUrgencyScoreBonus;
			Func<GameObject, GameObject, string[], bool> aura = input.HasAnyAura;

			if (WarlockRotationDotTracker.IsDotFading(g, dots.LastCoaAtByTarget, ml.CoaDurationSec, now, ml.DotUrgencyWindowSec)
				&& !aura(target, client.Player, new[] { "Curse of Agony", "Проклятие агонии" }))
			{
				coa += b;
			}

			if (WarlockRotationDotTracker.IsDotFading(g, dots.LastCorruptionAtByTarget, ml.CorruptionDurationSec, now, ml.DotUrgencyWindowSec)
				&& !aura(target, client.Player, new[] { "Corruption", "Порча" }))
			{
				cor += b;
			}

			if (WarlockRotationDotTracker.IsDotFading(g, dots.LastImmolateAtByTarget, ml.ImmolateDurationSec, now, ml.DotUrgencyWindowSec)
				&& !aura(target, client.Player, new[] { "Immolate", "Жертвенный огонь" }))
			{
				immo += b;
			}

			int h = input.CountNearbyHostileUnits18 != null ? input.CountNearbyHostileUnits18() : 0;
			if (h >= ml.PackHostilesForFearBonus)
			{
				f += ml.PackFearScoreBonus;
			}

			if (!input.ShortTtk
				&& client.Player.ManaPct < ml.ManaProjectedLowManaPct
				&& (coa + cor + immo) > (WarlockScoreBaseCoa + WarlockScoreBaseCorruption + WarlockScoreBaseImmolate - 30))
			{
				lt += ml.LifeTapScoreBonusFromLowManaProjected;
			}
		}

		private static int ClampWarlockScore(int value)
		{
			if (value < WarlockScoreMin)
			{
				return WarlockScoreMin;
			}

			if (value > WarlockScoreMax)
			{
				return WarlockScoreMax;
			}

			return value;
		}
	}
}
