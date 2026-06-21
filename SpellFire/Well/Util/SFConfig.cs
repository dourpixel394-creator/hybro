using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SpellFire.Well.Util
{
	[JsonObject(MemberSerialization.OptIn)]
	public class SFConfig
	{
		private const string DefaultConfigFile = "config.json";

		[JsonProperty("global")]
		public static GlobalConfig Global { get; set; }

		[JsonProperty("presets")]
		public Preset[] Presets { get; set; }

		public static SFConfig LoadConfig(string configFile = DefaultConfigFile)
		{
			var candidates = BuildConfigCandidates(configFile);
			Exception lastError = null;
			foreach (var path in candidates)
			{
				try
				{
					if (!File.Exists(path))
					{
						continue;
					}

					var content = Encoding.UTF8.GetString(File.ReadAllBytes(path));
					var loaded = JsonConvert.DeserializeObject<SFConfig>(content);
					if (loaded != null)
					{
						return loaded;
					}
				}
				catch (Exception ex)
				{
					lastError = ex;
				}
			}

			if (lastError != null)
			{
				throw new InvalidOperationException($"Unable to load config. Last error: {lastError.Message}", lastError);
			}

			throw new FileNotFoundException($"Config file not found. Checked: {string.Join(", ", candidates)}");
		}

		private static IEnumerable<string> BuildConfigCandidates(string configFile)
		{
			if (Path.IsPathRooted(configFile))
			{
				yield return Path.GetFullPath(configFile);
				yield break;
			}

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var candidateList = new List<string>();
			void AddCandidate(string path)
			{
				if (string.IsNullOrWhiteSpace(path))
				{
					return;
				}

				var full = Path.GetFullPath(path);
				if (seen.Add(full))
				{
					// yield from local function is not allowed, store via closure
					candidateList.Add(full);
				}
			}

			AddCandidate(Path.Combine(Environment.CurrentDirectory, configFile));
			AddCandidate(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configFile));
			AddCandidate(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", configFile));
			AddCandidate(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Resources", configFile));

			foreach (var c in candidateList)
			{
				yield return c;
			}
		}
	}

	[Serializable]
	public class GlobalConfig
	{
		[JsonProperty("wowDir")]
		public string WowDir { get; set; }

		[JsonProperty("luaPlugFunctionName")]
		public string LuaPlugFunctionName { get; set; }

		[JsonProperty("dllName")]
		public string DllName { get; set; }

		[JsonProperty("mmapsDirPath")]
		public string MovementMapsDirectoryPath { get; set; }

		[JsonProperty("navServerHost")]
		public string NavServerHost { get; set; }

		[JsonProperty("navServerPort")]
		public int NavServerPort { get; set; }

		[JsonProperty("navServerExePath")]
		public string NavServerExePath { get; set; }

		[JsonProperty("navServerAutoStart")]
		public bool NavServerAutoStart { get; set; }

		/// <summary>Опционально. Слоты панели и пороги TTK для ML/бандита (решение NearestTargetInteract + Warlock). Текст для людей — в JSON-поле info.</summary>
		[JsonProperty("warlockCombatLearning")]
		public WarlockCombatLearningConfig WarlockCombatLearning { get; set; }
	}

	/// <summary>Параметры боя/бандита Warlock: слоты, дистанции, TTK, лог-прокат (A/B), тик-цикл. global.warlockCombatLearning в config.json.</summary>
	[Serializable]
	[JsonObject(MemberSerialization.OptIn)]
	public class WarlockCombatLearningConfig
	{
		[JsonProperty("info")]
		public string Info { get; set; }

		/// <summary>
		/// При старте NearestTargetInteract: сканировать панель 1–36 и подставлять слоты по имени спелла (EN/RU, любой ранг).
		/// Макросы не маппятся — на панели должны быть сами спеллы. <c>null</c> / отсутствие ключа в JSON = включено; явно <c>false</c> = выкл.
		/// </summary>
		[JsonProperty("autoDiscoverActionBarSlots", DefaultValueHandling = DefaultValueHandling.Ignore)]
		public bool? AutoDiscoverActionBarSlots { get; set; }

		[JsonProperty("slotDemonSkin")]
		public int SlotDemonSkin { get; set; } = 1;

		[JsonProperty("slotAttack")]
		public int SlotAttack { get; set; } = 2;

		[JsonProperty("slotLifeTap")]
		public int SlotLifeTap { get; set; } = 2;

		[JsonProperty("slotCoa")]
		public int SlotCoa { get; set; } = 3;

		[JsonProperty("slotCorruption")]
		public int SlotCorruption { get; set; } = 4;

		[JsonProperty("slotImmolate")]
		public int SlotImmolate { get; set; } = 5;

		[JsonProperty("slotShadowBolt")]
		public int SlotShadowBolt { get; set; } = 6;

		[JsonProperty("offensiveSlots")]
		public int[] OffensiveSlots { get; set; } = { 3, 4, 5, 6 };

		[JsonProperty("slotFear")]
		public int SlotFear { get; set; } = 7;

		[JsonProperty("slotCow")]
		public int SlotCow { get; set; } = 8;

		/// <summary>Панель: Summon Voidwalker (призыв демона Бездны). См. slotSummonVoidwalker в config.</summary>
		[JsonProperty("slotSummonVoidwalker")]
		public int SlotSummonVoidwalker { get; set; } = 9;

		/// <summary>После воскрешения: каст призыва Voidwalker + перевод питомца в Defensive (защита), если питомец на месте.</summary>
		[JsonProperty("summonVoidwalkerAfterResurrect")]
		public bool SummonVoidwalkerAfterResurrect { get; set; } = true;

		[JsonProperty("petDefensiveModeAfterResurrect")]
		public bool PetDefensiveModeAfterResurrect { get; set; } = true;

		[JsonProperty("extraDangerousCastSpellIds")]
		public int[] ExtraDangerousCastSpellIds { get; set; } = Array.Empty<int>();

		[JsonProperty("rangedEngageDistance")]
		public double RangedEngageDistance { get; set; } = 28;

		[JsonProperty("rangedDisengageDistance")]
		public double RangedDisengageDistance { get; set; } = 33;

		[JsonProperty("preferredRangedDistance")]
		public double PreferredRangedDistance { get; set; } = 21;

		[JsonProperty("tooCloseDistance")]
		public double TooCloseDistance { get; set; } = 11.5;

		[JsonProperty("noKiteMeleeDistance")]
		public double NoKiteMeleeDistance { get; set; } = 9;

		[JsonProperty("kiteStartDistance")]
		public double KiteStartDistance { get; set; } = 14;

		[JsonProperty("kiteStepDistance")]
		public double KiteStepDistance { get; set; } = 8;

		[JsonProperty("dangerLosExtraStep")]
		public double DangerLosExtraStep { get; set; } = 2;

		[JsonProperty("coaDurationSec")]
		public int CoaDurationSec { get; set; } = 24;

		[JsonProperty("corruptionDurationSec")]
		public int CorruptionDurationSec { get; set; } = 18;

		[JsonProperty("immolateDurationSec")]
		public int ImmolateDurationSec { get; set; } = 15;

		[JsonProperty("dotUrgencyWindowSec")]
		public double DotUrgencyWindowSec { get; set; } = 4;

		[JsonProperty("dotUrgencyScoreBonus")]
		public int DotUrgencyScoreBonus { get; set; } = 12;

		[JsonProperty("manaProjectedLowManaPct")]
		public int ManaProjectedLowManaPct { get; set; } = 22;

		[JsonProperty("lifeTapScoreBonusFromLowManaProjected")]
		public int LifeTapScoreBonusFromLowManaProjected { get; set; } = 10;

		[JsonProperty("packHostilesForFearBonus")]
		public int PackHostilesForFearBonus { get; set; } = 3;

		[JsonProperty("packFearScoreBonus")]
		public int PackFearScoreBonus { get; set; } = 8;

		[JsonProperty("packRetabMinHostiles")]
		public int PackRetabMinHostiles { get; set; } = 3;

		[JsonProperty("packRetabCooldownMs")]
		public int PackRetabCooldownMs { get; set; } = 2800;

		[JsonProperty("deduplicateBanditStepsPerEpisode")]
		public bool DeduplicateBanditStepsPerEpisode { get; set; } = true;

		[JsonProperty("ttkShortSec")]
		public double TtkShortSec { get; set; } = 8.5;

		[JsonProperty("shortTtkLowTargetHp")]
		public int ShortTtkLowTargetHp { get; set; } = 42;

		[JsonProperty("shortTtkVeryLowTargetHp")]
		public int ShortTtkVeryLowTargetHp { get; set; } = 30;

		[JsonProperty("shortTtkLowManaThreshold")]
		public int ShortTtkLowManaThreshold { get; set; } = 24;

		[JsonProperty("banditRewardTtkFastSec")]
		public double BanditRewardTtkFastSec { get; set; } = 6;

		[JsonProperty("banditRewardTtkGoodSec")]
		public double BanditRewardTtkGoodSec { get; set; } = 12;

		[JsonProperty("banditRewardTtkSlowSec")]
		public double BanditRewardTtkSlowSec { get; set; } = 28;

		[JsonProperty("banditRewardTtkVerySlowSec")]
		public double BanditRewardTtkVerySlowSec { get; set; } = 38;

		[JsonProperty("banditFastKillLowIncomingDpsMax")]
		public double BanditFastKillLowIncomingDpsMax { get; set; } = 1.2;

		[JsonProperty("banditFastKillTtkMaxSec")]
		public double BanditFastKillTtkMaxSec { get; set; } = 15;

		[JsonProperty("banditFastKillSuccessBonus")]
		public double BanditFastKillSuccessBonus { get; set; } = 0.06;

		[JsonProperty("banditStallSingleTargetTtkSec")]
		public double BanditStallSingleTargetTtkSec { get; set; } = 90;

		[JsonProperty("banditStallSuccessPenalty")]
		public double BanditStallSuccessPenalty { get; set; } = 0.08;

		[JsonProperty("banditPeakHostilesForStallCheck")]
		public int BanditPeakHostilesForStallCheck { get; set; } = 2;

		[JsonProperty("combatLogSubdirectory")]
		public string CombatLogSubdirectory { get; set; }

		[JsonProperty("solutionTickDelayMs")]
		public int SolutionTickDelayMs { get; set; } = 8;

		[JsonProperty("solutionTickJitterMaxMs")]
		public int SolutionTickJitterMaxMs { get; set; } = 24;

		[JsonProperty("verifyDotCastsWithLua")]
		public bool VerifyDotCastsWithLua { get; set; } = true;

		[JsonProperty("verifyDotCastDelayMs")]
		public int VerifyDotCastDelayMs { get; set; } = 60;

		[JsonProperty("kiteStrafeAngleDeg")]
		public double KiteStrafeAngleDeg { get; set; } = 16;

		[JsonProperty("dangerStrafeAngleDeg")]
		public double DangerStrafeAngleDeg { get; set; } = 38;

		[JsonProperty("kiteUseDeterministicStrafe")]
		public bool KiteUseDeterministicStrafe { get; set; } = true;

		[JsonProperty("multiDotEnabled")]
		public bool MultiDotEnabled { get; set; } = true;

		[JsonProperty("multiDotMinHostiles")]
		public int MultiDotMinHostiles { get; set; } = 2;

		[JsonProperty("multiDotMaxAppliesPerRotationTick")]
		public int MultiDotMaxAppliesPerRotationTick { get; set; } = 1;

		[JsonProperty("multiDotRangedYards")]
		public double MultiDotRangedYards { get; set; } = 28;

		[JsonProperty("multiDotAfterMainHasCorruption")]
		public bool MultiDotAfterMainHasCorruption { get; set; } = true;

		[JsonProperty("multiDotApplyCoaOnAdds")]
		public bool MultiDotApplyCoaOnAdds { get; set; } = false;

		[JsonProperty("multiDotApplyCorruptionOnAdds")]
		public bool MultiDotApplyCorruptionOnAdds { get; set; } = true;

		[JsonProperty("multiDotMinPlayerHealthPct")]
		public int MultiDotMinPlayerHealthPct { get; set; } = 22;

		[JsonProperty("multiDotMinPlayerManaPct")]
		public int MultiDotMinPlayerManaPct { get; set; } = 14;

		/// <summary>Имя подпапки внутри logs/ для A/B: только буквы, цифры, - _.</summary>
		public static string SanitizeLogSubdirectory(string s)
		{
			if (string.IsNullOrWhiteSpace(s))
			{
				return null;
			}

			var t = new string(
				s.Trim()
					.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
					.ToArray());
			return string.IsNullOrEmpty(t) ? null : t;
		}

		/// <summary>Копия с валидными полями.</summary>
		public static WarlockCombatLearningConfig CreateSanitized(WarlockCombatLearningConfig c)
		{
			var d = new WarlockCombatLearningConfig();
			if (c != null)
			{
				d.Info = c.Info;
				d.AutoDiscoverActionBarSlots = c.AutoDiscoverActionBarSlots;
				d.SlotDemonSkin = ClampActionSlot(c.SlotDemonSkin, 1);
				d.SlotAttack = ClampActionSlot(c.SlotAttack, 2);
				d.SlotLifeTap = ClampActionSlot(c.SlotLifeTap, 2);
				d.SlotCoa = ClampActionSlot(c.SlotCoa, 3);
				d.SlotCorruption = ClampActionSlot(c.SlotCorruption, 4);
				d.SlotImmolate = ClampActionSlot(c.SlotImmolate, 5);
				d.SlotShadowBolt = ClampActionSlot(c.SlotShadowBolt, 6);
				d.OffensiveSlots = NormalizeOffensiveSlots(c.OffensiveSlots);
				d.SlotFear = ClampActionSlot(c.SlotFear, 7);
				d.SlotCow = ClampActionSlot(c.SlotCow, 8);
				d.SlotSummonVoidwalker = ClampActionSlot(c.SlotSummonVoidwalker, 9);
				d.SummonVoidwalkerAfterResurrect = c.SummonVoidwalkerAfterResurrect;
				d.PetDefensiveModeAfterResurrect = c.PetDefensiveModeAfterResurrect;
				d.ExtraDangerousCastSpellIds = c.ExtraDangerousCastSpellIds != null
					? c.ExtraDangerousCastSpellIds.Distinct().ToArray()
					: Array.Empty<int>();
				d.RangedEngageDistance = c.RangedEngageDistance > 1 ? c.RangedEngageDistance : 28;
				d.RangedDisengageDistance = c.RangedDisengageDistance > 1 ? c.RangedDisengageDistance : 33;
				d.PreferredRangedDistance = c.PreferredRangedDistance > 1 ? c.PreferredRangedDistance : 21;
				d.TooCloseDistance = c.TooCloseDistance > 0.5 ? c.TooCloseDistance : 11.5;
				d.NoKiteMeleeDistance = c.NoKiteMeleeDistance > 0.5 ? c.NoKiteMeleeDistance : 9;
				d.KiteStartDistance = c.KiteStartDistance > 0.5 ? c.KiteStartDistance : 14;
				d.KiteStepDistance = c.KiteStepDistance > 0.5 ? c.KiteStepDistance : 8;
				d.DangerLosExtraStep = c.DangerLosExtraStep >= 0 ? c.DangerLosExtraStep : 2;
				d.CoaDurationSec = c.CoaDurationSec > 0 ? c.CoaDurationSec : 24;
				d.CorruptionDurationSec = c.CorruptionDurationSec > 0 ? c.CorruptionDurationSec : 18;
				d.ImmolateDurationSec = c.ImmolateDurationSec > 0 ? c.ImmolateDurationSec : 15;
				d.DotUrgencyWindowSec = c.DotUrgencyWindowSec > 0.2 ? c.DotUrgencyWindowSec : 4;
				d.DotUrgencyScoreBonus = c.DotUrgencyScoreBonus >= 0 ? c.DotUrgencyScoreBonus : 12;
				d.ManaProjectedLowManaPct = c.ManaProjectedLowManaPct > 0 ? c.ManaProjectedLowManaPct : 22;
				d.LifeTapScoreBonusFromLowManaProjected = c.LifeTapScoreBonusFromLowManaProjected >= 0 ? c.LifeTapScoreBonusFromLowManaProjected : 10;
				d.PackHostilesForFearBonus = c.PackHostilesForFearBonus > 0 ? c.PackHostilesForFearBonus : 3;
				d.PackFearScoreBonus = c.PackFearScoreBonus >= 0 ? c.PackFearScoreBonus : 8;
				d.PackRetabMinHostiles = c.PackRetabMinHostiles > 0 ? c.PackRetabMinHostiles : 3;
				d.PackRetabCooldownMs = c.PackRetabCooldownMs > 200 ? c.PackRetabCooldownMs : 2800;
				d.DeduplicateBanditStepsPerEpisode = c.DeduplicateBanditStepsPerEpisode;
				d.TtkShortSec = c.TtkShortSec > 0 ? c.TtkShortSec : 8.5;
				d.ShortTtkLowTargetHp = c.ShortTtkLowTargetHp > 0 ? c.ShortTtkLowTargetHp : 42;
				d.ShortTtkVeryLowTargetHp = c.ShortTtkVeryLowTargetHp > 0 ? c.ShortTtkVeryLowTargetHp : 30;
				d.ShortTtkLowManaThreshold = c.ShortTtkLowManaThreshold >= 0 ? c.ShortTtkLowManaThreshold : 24;
				d.BanditRewardTtkFastSec = c.BanditRewardTtkFastSec > 0 ? c.BanditRewardTtkFastSec : 6;
				d.BanditRewardTtkGoodSec = c.BanditRewardTtkGoodSec > 0 ? c.BanditRewardTtkGoodSec : 12;
				d.BanditRewardTtkSlowSec = c.BanditRewardTtkSlowSec > 0 ? c.BanditRewardTtkSlowSec : 28;
				d.BanditRewardTtkVerySlowSec = c.BanditRewardTtkVerySlowSec > 0 ? c.BanditRewardTtkVerySlowSec : 38;
				d.BanditFastKillLowIncomingDpsMax = c.BanditFastKillLowIncomingDpsMax > 0 ? c.BanditFastKillLowIncomingDpsMax : 1.2;
				d.BanditFastKillTtkMaxSec = c.BanditFastKillTtkMaxSec > 0 ? c.BanditFastKillTtkMaxSec : 15;
				d.BanditFastKillSuccessBonus = c.BanditFastKillSuccessBonus >= 0 ? c.BanditFastKillSuccessBonus : 0.06;
				d.BanditStallSingleTargetTtkSec = c.BanditStallSingleTargetTtkSec > 0 ? c.BanditStallSingleTargetTtkSec : 90;
				d.BanditStallSuccessPenalty = c.BanditStallSuccessPenalty >= 0 ? c.BanditStallSuccessPenalty : 0.08;
				d.BanditPeakHostilesForStallCheck = c.BanditPeakHostilesForStallCheck >= 0 ? c.BanditPeakHostilesForStallCheck : 2;
				d.CombatLogSubdirectory = SanitizeLogSubdirectory(c.CombatLogSubdirectory);
				d.SolutionTickDelayMs = c.SolutionTickDelayMs >= 1 ? Math.Min(c.SolutionTickDelayMs, 100) : 8;
				d.SolutionTickJitterMaxMs = c.SolutionTickJitterMaxMs >= 0 ? Math.Min(c.SolutionTickJitterMaxMs, 100) : 24;
				d.VerifyDotCastsWithLua = c.VerifyDotCastsWithLua;
				d.VerifyDotCastDelayMs = c.VerifyDotCastDelayMs >= 0 ? Math.Min(c.VerifyDotCastDelayMs, 100) : 60;
				d.KiteStrafeAngleDeg = c.KiteStrafeAngleDeg > 0 ? c.KiteStrafeAngleDeg : 16;
				d.DangerStrafeAngleDeg = c.DangerStrafeAngleDeg > 0 ? c.DangerStrafeAngleDeg : 38;
				d.KiteUseDeterministicStrafe = c.KiteUseDeterministicStrafe;
				d.MultiDotEnabled = c.MultiDotEnabled;
				d.MultiDotMinHostiles = c.MultiDotMinHostiles > 1 ? c.MultiDotMinHostiles : 2;
				d.MultiDotMaxAppliesPerRotationTick = c.MultiDotMaxAppliesPerRotationTick > 0 ? c.MultiDotMaxAppliesPerRotationTick : 1;
				d.MultiDotRangedYards = c.MultiDotRangedYards > 1 ? c.MultiDotRangedYards : 28;
				d.MultiDotAfterMainHasCorruption = c.MultiDotAfterMainHasCorruption;
				d.MultiDotApplyCoaOnAdds = c.MultiDotApplyCoaOnAdds;
				d.MultiDotApplyCorruptionOnAdds = c.MultiDotApplyCorruptionOnAdds;
				d.MultiDotMinPlayerHealthPct = c.MultiDotMinPlayerHealthPct >= 0 && c.MultiDotMinPlayerHealthPct < 100
					? c.MultiDotMinPlayerHealthPct
					: 22;
				d.MultiDotMinPlayerManaPct = c.MultiDotMinPlayerManaPct >= 0 && c.MultiDotMinPlayerManaPct < 100
					? c.MultiDotMinPlayerManaPct
					: 14;
			}
			else
			{
				d.AutoDiscoverActionBarSlots = true;
				d.OffensiveSlots = NormalizeOffensiveSlots(null);
				d.SlotDemonSkin = 1;
				d.SlotAttack = 2;
				d.SlotLifeTap = 2;
				d.SlotCoa = 3;
				d.SlotCorruption = 4;
				d.SlotImmolate = 5;
				d.SlotShadowBolt = 6;
				d.SlotFear = 7;
				d.SlotCow = 8;
				d.SlotSummonVoidwalker = 9;
				d.SummonVoidwalkerAfterResurrect = true;
				d.PetDefensiveModeAfterResurrect = true;
				d.TtkShortSec = 8.5;
				d.ShortTtkLowTargetHp = 42;
				d.ShortTtkVeryLowTargetHp = 30;
				d.ShortTtkLowManaThreshold = 24;
				d.BanditRewardTtkFastSec = 6;
				d.BanditRewardTtkGoodSec = 12;
				d.BanditRewardTtkSlowSec = 28;
				d.BanditRewardTtkVerySlowSec = 38;
			}

			SanitizeBanditTtkOrder(d);
			return d;
		}

		private static int ClampActionSlot(int s, int fallback)
		{
			if (s < 1 || s > 120)
			{
				return fallback;
			}

			return s;
		}

		public static int[] NormalizeOffensiveSlots(int[] slots)
		{
			if (slots == null || slots.Length == 0)
			{
				return new[] { 3, 4, 5, 6 };
			}

			var list = slots.Where(s => s >= 1 && s <= 120).Distinct().ToArray();
			return list.Length > 0 ? list : new[] { 3, 4, 5, 6 };
		}

		private static void SanitizeBanditTtkOrder(WarlockCombatLearningConfig d)
		{
			double f = d.BanditRewardTtkFastSec;
			double g = d.BanditRewardTtkGoodSec;
			double s = d.BanditRewardTtkSlowSec;
			double v = d.BanditRewardTtkVerySlowSec;
			if (f < g && g < s && s < v && f > 0)
			{
				return;
			}

			d.BanditRewardTtkFastSec = 6;
			d.BanditRewardTtkGoodSec = 12;
			d.BanditRewardTtkSlowSec = 28;
			d.BanditRewardTtkVerySlowSec = 38;
		}
	}

	public class Preset
	{
		[JsonProperty("id")]
		public string Id { get; set; }

		[JsonProperty("clients")]
		public ClientLaunchSettings[] Clients { get; set; }

		public override string ToString()
		{
			return Id;
		}
	}

	public class ClientLaunchSettings
	{
		[JsonProperty("login")]
		public string Login { get; set; }

		[JsonProperty("password")]
		public string Password { get; set; }

		[JsonProperty("character")]
		public string Character { get; set; }

		[JsonProperty("gameConfig")]
		public string GameConfig { get; set; }

		[JsonProperty("solution")]
		public string Solution { get; set; }
	}
}
