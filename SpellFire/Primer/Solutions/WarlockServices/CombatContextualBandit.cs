using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Контекстный бандит (contextual bandit) по дискретному контексту
	/// + линейная аппроксимация ценности действия (LMS, метод наименьших квадратов) на фиксированном векторе фич.
	/// Обновление по исходу боя: Monte Carlo (весь эпизод — один сигнал награды R).
	/// </summary>
	public sealed class CombatContextualBandit
	{
		/// <summary>База 18 + 7: entry-loss/kill/fail buckets, melee/emergency pressure, fear flags.</summary>
		public const int FeatureDim = 25;
		/// <summary>Клип награды для отображения в tabular-ветке (многофакторная R может выходить за [-1,1]).</summary>
		private const double TableMeanClip = 1.35;

		// Масштаб бонусов к целочисленному action score (подобрано под 1..200 очков)
		private const int TableScale = 14;
		private const int LinearScale = 10;
		// Скорость обновления таблицы (сглаживание к средней награде)
		private const double AlphaTable = 0.22;
		// Скорость линейного шага
		private const double LmsLearningRate = 0.08;
		private const double LinearClip = 1.2;
		// L2-зажим, чтобы веса не взрывались
		private const double WeightL2 = 0.00015;

		private readonly Dictionary<string, Dictionary<string, ArmTableEntry>> _table = new Dictionary<string, Dictionary<string, ArmTableEntry>>();
		private readonly Dictionary<string, double[]> _linear = new Dictionary<string, double[]>();

		public struct LearningStep
		{
			public string ContextKey;
			public string ActionKey;
			/// <summary>Копия вектора фиксированной длины FeatureDim.</summary>
			public double[] Features;
		}

		public sealed class ArmTableEntry
		{
			public int N { get; set; }
			/// <summary>Ожидаемая награда (сжатая эмпирика).</summary>
			public double MeanR { get; set; }
		}

		private sealed class BanditFileDto
		{
			public Dictionary<string, Dictionary<string, ArmTableEntry>> Table { get; set; }
			public Dictionary<string, List<double>> Linear { get; set; }
		}

		/// <summary>Строит дискретный ключ контекста (бакеты, bucket — диапазоны). P — пиковая пачка, K — стресс кулдаунов (CD).</summary>
		public static string BuildContextKey(
			int stateOrdinal,
			int hpBucket,
			int manaBucket,
			int distBucket,
			int threat01,
			int enemyCast01,
			int modeOrdinal,
			int shortTtk01,
			int targetHpBucket,
			int hostilesBucket,
			int peakPackBucket,
			int cdStressBucket,
			int entryLossStreakBucket,
			int entryKillRateBucket,
			int entryCastFailRateBucket,
			int meleeTimeBucket,
			int emergencyDurationBucket,
			int fearRecently01,
			int fearEffective01)
		{
			hpBucket = Math.Max(0, Math.Min(3, hpBucket));
			manaBucket = Math.Max(0, Math.Min(3, manaBucket));
			distBucket = Math.Max(0, Math.Min(2, distBucket));
			targetHpBucket = Math.Max(0, Math.Min(3, targetHpBucket));
			hostilesBucket = Math.Max(0, Math.Min(3, hostilesBucket));
			peakPackBucket = Math.Max(0, Math.Min(3, peakPackBucket));
			cdStressBucket = Math.Max(0, Math.Min(2, cdStressBucket));
			entryLossStreakBucket = Math.Max(0, Math.Min(3, entryLossStreakBucket));
			entryKillRateBucket = Math.Max(0, Math.Min(3, entryKillRateBucket));
			entryCastFailRateBucket = Math.Max(0, Math.Min(3, entryCastFailRateBucket));
			meleeTimeBucket = Math.Max(0, Math.Min(3, meleeTimeBucket));
			emergencyDurationBucket = Math.Max(0, Math.Min(3, emergencyDurationBucket));
			stateOrdinal = Math.Max(0, stateOrdinal);
			modeOrdinal = Math.Max(0, modeOrdinal);
			return $"c{stateOrdinal}.h{hpBucket}.m{manaBucket}.d{distBucket}.t{threat01}.e{enemyCast01}.o{modeOrdinal}.s{shortTtk01}.g{targetHpBucket}.H{hostilesBucket}.P{peakPackBucket}.K{cdStressBucket}.L{entryLossStreakBucket}.W{entryKillRateBucket}.F{entryCastFailRateBucket}.M{meleeTimeBucket}.R{emergencyDurationBucket}.fr{fearRecently01}.fe{fearEffective01}";
		}

		/// <summary>Нормированные фичи для линейной ветки. 0–11: база; 12: пиковая пачка; 13–15: норм. CD (Life Tap, averaged DoT+SB, Fear); 16: опасный каст; 17: категория угрозы (0–1).</summary>
		public static double[] BuildFeatureVector(
			float playerHpPct,
			float playerManaPct,
			float distance,
			bool threat,
			bool enemyCast,
			int combatStateOrdinal,
			int modeOrdinal,
			bool shortTtk,
			float targetHpPct,
			int hostileCount,
			int emergencyStateOrdinal,
			int peakHostilesInFight,
			float cdLifeTap,
			float cdOffensive,
			float cdFear,
			bool dangerousCast,
			float threatCategory01,
			float entryLossStreak01,
			float entryKillRate01,
			float entryCastFailRate01,
			float timeInMelee01,
			float emergencyDuration01,
			bool fearRecently,
			bool fearEffective)
		{
			var x = new double[FeatureDim];
			x[0] = 1.0;
			x[1] = Math.Max(0, Math.Min(1, playerHpPct / 100.0));
			x[2] = Math.Max(0, Math.Min(1, playerManaPct / 100.0));
			x[3] = Math.Max(0, Math.Min(1, distance / 35.0));
			x[4] = threat ? 1.0 : 0.0;
			x[5] = enemyCast ? 1.0 : 0.0;
			x[6] = Math.Max(0, Math.Min(1, combatStateOrdinal / 5.0));
			x[7] = Math.Max(0, Math.Min(1, modeOrdinal / 2.0));
			x[8] = shortTtk ? 1.0 : 0.0;
			x[9] = Math.Max(0, Math.Min(1, targetHpPct / 100.0));
			x[10] = Math.Max(0, Math.Min(1, hostileCount / 4.0));
			x[11] = combatStateOrdinal == emergencyStateOrdinal ? 1.0 : 0.0;
			x[12] = Math.Max(0, Math.Min(1, peakHostilesInFight / 5.0));
			x[13] = Math.Max(0, Math.Min(1, cdLifeTap));
			x[14] = Math.Max(0, Math.Min(1, cdOffensive));
			x[15] = Math.Max(0, Math.Min(1, cdFear));
			x[16] = dangerousCast ? 1.0 : 0.0;
			x[17] = Math.Max(0, Math.Min(1, threatCategory01));
			x[18] = Math.Max(0, Math.Min(1, entryLossStreak01));
			x[19] = Math.Max(0, Math.Min(1, entryKillRate01));
			x[20] = Math.Max(0, Math.Min(1, entryCastFailRate01));
			x[21] = Math.Max(0, Math.Min(1, timeInMelee01));
			x[22] = Math.Max(0, Math.Min(1, emergencyDuration01));
			x[23] = fearRecently ? 1.0 : 0.0;
			x[24] = fearEffective ? 1.0 : 0.0;
			return x;
		}

		/// <summary>Бонус в целочисленные «очки» к скору действия. Оба канала слабее rule-based, чтобы не ломать купру.</summary>
		public BanditActionBonuses GetActionBonuses(string actionKey, string contextKey, IReadOnlyList<double> features)
		{
			if (string.IsNullOrEmpty(actionKey) || features == null || features.Count != FeatureDim)
			{
				return new BanditActionBonuses();
			}

			// Таблица: средняя ожидаемая награда per (context, action)
			int tb = 0;
			if (!string.IsNullOrEmpty(contextKey) && _table.TryGetValue(contextKey, out var byAction) && byAction.TryGetValue(actionKey, out var arm) && arm.N > 0)
			{
				tb = (int)Math.Round(Clamp(arm.MeanR, -TableMeanClip, TableMeanClip) * TableScale);
			}

			// Линейная: w_a^T x
			int lb = 0;
			if (_linear.TryGetValue(actionKey, out var w) && w != null && w.Length == FeatureDim)
			{
				double pred = Dot(w, features);
				lb = (int)Math.Round(Clamp(pred, -LinearClip, LinearClip) * LinearScale);
			}

			return new BanditActionBonuses { TableBonus = tb, LinearBonus = lb };
		}

		/// <summary>Завершение эпизода: многофакторная награда R (композит) на все (context, action) в траектории (Monte Carlo).</summary>
		/// <param name="deduplicateByContextAndAction">true — схлопнуть шаги с одинаковой парой (context, action) (последняя копия фич), меньше перекоса от спама одного каста.</param>
		public void CompleteEpisode(double reward, IReadOnlyList<LearningStep> steps, bool deduplicateByContextAndAction = false)
		{
			if (steps == null || steps.Count == 0)
			{
				return;
			}

			IReadOnlyList<LearningStep> eff = steps;
			if (deduplicateByContextAndAction)
			{
				var map = new Dictionary<string, LearningStep>(StringComparer.Ordinal);
				for (int i = 0; i < steps.Count; i++)
				{
					var s = steps[i];
					if (string.IsNullOrEmpty(s.ContextKey) || string.IsNullOrEmpty(s.ActionKey))
					{
						continue;
					}

					map[s.ContextKey + "\0" + s.ActionKey] = s;
				}

				eff = map.Count > 0 ? map.Values.ToList() : steps;
			}

			double r = reward;

			// 1) Табличное обновление
			foreach (var s in eff)
			{
				if (string.IsNullOrEmpty(s.ContextKey) || string.IsNullOrEmpty(s.ActionKey))
				{
					continue;
				}

				if (!_table.TryGetValue(s.ContextKey, out var byA))
				{
					byA = new Dictionary<string, ArmTableEntry>();
					_table[s.ContextKey] = byA;
				}

				if (!byA.TryGetValue(s.ActionKey, out var arm))
				{
					arm = new ArmTableEntry { N = 0, MeanR = 0 };
					byA[s.ActionKey] = arm;
				}

				arm.N++;
				if (arm.N == 1)
				{
					arm.MeanR = r;
				}
				else
				{
					arm.MeanR = arm.MeanR + AlphaTable * (r - arm.MeanR);
				}
			}

			// 2) LMS по каждому (action, x): w <- w + η (R - w^T x) x - λ w
			foreach (var s in eff)
			{
				if (string.IsNullOrEmpty(s.ActionKey) || s.Features == null || s.Features.Length != FeatureDim)
				{
					continue;
				}

				if (!_linear.TryGetValue(s.ActionKey, out var w))
				{
					w = new double[FeatureDim];
					_linear[s.ActionKey] = w;
				}

				double pred = Dot(w, s.Features);
				double err = r - pred;
				for (int i = 0; i < FeatureDim; i++)
				{
					w[i] = w[i] + LmsLearningRate * err * s.Features[i] - WeightL2 * w[i];
					if (w[i] > 2.0) w[i] = 2.0;
					if (w[i] < -2.0) w[i] = -2.0;
				}
			}
		}

		public void Load(string filePath)
		{
			try
			{
				if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
				{
					return;
				}

				var json = File.ReadAllText(filePath);
				var dto = JsonConvert.DeserializeObject<BanditFileDto>(json);
				if (dto == null)
				{
					return;
				}

				_table.Clear();
				_linear.Clear();
				if (dto.Table != null)
				{
					foreach (var kv in dto.Table)
					{
						_table[kv.Key] = kv.Value ?? new Dictionary<string, ArmTableEntry>();
					}
				}

				if (dto.Linear != null)
				{
					foreach (var kv in dto.Linear)
					{
						if (kv.Value == null)
						{
							continue;
						}

						var arr = kv.Value.ToArray();
						_linear[kv.Key] = PadOrTruncateWeights(arr);
					}
				}
			}
			catch
			{
			}
		}

		public void Save(string filePath)
		{
			try
			{
				if (string.IsNullOrEmpty(filePath))
				{
					return;
				}

				var dir = Path.GetDirectoryName(filePath);
				if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
				{
					Directory.CreateDirectory(dir);
				}

				var dto = new BanditFileDto
				{
					Table = _table,
					Linear = _linear.ToDictionary(
						p => p.Key,
						p => p.Value?.ToList() ?? new List<double>(new double[FeatureDim]))
				};

				File.WriteAllText(filePath, JsonConvert.SerializeObject(dto, Formatting.Indented));
			}
			catch
			{
			}
		}

		/// <summary>Грубый бакет «все GCD/кулы в откате» для ключа (0: легко, 1: средне, 2: ждём CD).</summary>
		public static int CategorizeCdStress(float cdOffensive, float cdFear, float cdLifeTap)
		{
			float m = Math.Max(Math.Max(cdOffensive, cdFear), cdLifeTap);
			if (m < 0.28f)
			{
				return 0;
			}

			if (m < 0.62f)
			{
				return 1;
			}

			return 2;
		}

		public int CountTableContexts()
		{
			return _table.Count;
		}

		public int CountLinearActions()
		{
			return _linear.Count;
		}

		private static double[] PadOrTruncateWeights(double[] arr)
		{
			if (arr == null)
			{
				return new double[FeatureDim];
			}

			if (arr.Length == FeatureDim)
			{
				return arr;
			}

			var n = new double[FeatureDim];
			int copy = Math.Min(arr.Length, FeatureDim);
			for (int i = 0; i < copy; i++)
			{
				n[i] = arr[i];
			}

			return n;
		}

		private static double Dot(double[] a, IReadOnlyList<double> b)
		{
			double s = 0;
			for (int i = 0; i < FeatureDim; i++)
			{
				s += a[i] * b[i];
			}
			return s;
		}

		private static double Clamp(double v, double lo, double hi)
		{
			if (v < lo)
			{
				return lo;
			}

			if (v > hi)
			{
				return hi;
			}

			return v;
		}
	}

	/// <summary>Бонусы к score действия: таблица (tabular) + линейная модель.</summary>
	public struct BanditActionBonuses
	{
		public int TableBonus;
		public int LinearBonus;
	}
}
