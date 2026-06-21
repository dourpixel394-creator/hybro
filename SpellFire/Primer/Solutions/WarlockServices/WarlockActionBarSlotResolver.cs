using System;
using System.Collections.Generic;
using System.Linq;
using SpellFire.Primer;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>
	/// Подставляет слоты <see cref="WarlockCombatLearningConfig"/> по реальному содержимому панели (только записи типа spell, не макросы).
	/// Имена сравниваются по подстроке (EN/RU), чтобы покрыть разные ранги.
	/// </summary>
	internal static class WarlockActionBarSlotResolver
	{
		internal static void TryApply(Client client, WarlockCombatLearningConfig cfg, Action<string> log)
		{
			if (client == null || cfg == null || cfg.AutoDiscoverActionBarSlots == false)
			{
				return;
			}

			var actions = WarlockActionBarReader.Scan(client);
			if (actions.Count == 0)
			{
				log?.Invoke("bar-resolve: панель пуста или скан не вернул данных (ожидаются spell-слоты, не только макросы)");
				return;
			}

			int changed = 0;
			if (TryPickSpellSlot(actions, MatchShadowBolt, out int sb) && sb != cfg.SlotShadowBolt)
			{
				cfg.SlotShadowBolt = sb;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchCorruption, out int cor) && cor != cfg.SlotCorruption)
			{
				cfg.SlotCorruption = cor;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchImmolate, out int im) && im != cfg.SlotImmolate)
			{
				cfg.SlotImmolate = im;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchCoa, out int coa) && coa != cfg.SlotCoa)
			{
				cfg.SlotCoa = coa;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchFear, out int fe) && fe != cfg.SlotFear)
			{
				cfg.SlotFear = fe;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchCow, out int cow) && cow != cfg.SlotCow)
			{
				cfg.SlotCow = cow;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchLifeTap, out int lt) && lt != cfg.SlotLifeTap)
			{
				cfg.SlotLifeTap = lt;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchDemonSkinOrArmor, out int ds) && ds != cfg.SlotDemonSkin)
			{
				cfg.SlotDemonSkin = ds;
				changed++;
			}

			if (TryPickSpellSlot(actions, MatchSummonVoidwalker, out int vw) && vw != cfg.SlotSummonVoidwalker)
			{
				cfg.SlotSummonVoidwalker = vw;
				changed++;
			}

			cfg.OffensiveSlots = RebuildOffensiveSlots(cfg);
			log?.Invoke(
				$"bar-resolve: slots shadowBolt={cfg.SlotShadowBolt}, corruption={cfg.SlotCorruption}, immolate={cfg.SlotImmolate}, "
				+ $"coa={cfg.SlotCoa}, fear={cfg.SlotFear}, cow={cfg.SlotCow}, lifeTap={cfg.SlotLifeTap}, demonSkin={cfg.SlotDemonSkin}, "
				+ $"void={cfg.SlotSummonVoidwalker}, offensive=[{string.Join(",", cfg.OffensiveSlots ?? Array.Empty<int>())}], changed={changed}");
		}

		private static int[] RebuildOffensiveSlots(WarlockCombatLearningConfig c)
		{
			var slots = new[] { c.SlotCoa, c.SlotCorruption, c.SlotImmolate, c.SlotShadowBolt };
			var ordered = new List<int>();
			foreach (var s in slots)
			{
				if (s >= 1 && s <= 120 && !ordered.Contains(s))
				{
					ordered.Add(s);
				}
			}

			return ordered.Count > 0 ? ordered.ToArray() : WarlockCombatLearningConfig.NormalizeOffensiveSlots(null);
		}

		private static bool TryPickSpellSlot(
			List<WarlockActionBarReader.BarAction> actions,
			Func<string, bool> nameMatch,
			out int slot)
		{
			slot = 0;
			int bestSlot = int.MaxValue;
			foreach (var a in actions)
			{
				if (!string.Equals(a.Type, "spell", StringComparison.OrdinalIgnoreCase) || a.Id <= 0)
				{
					continue;
				}

				var nm = WarlockActionBarReader.SanitizeActionName(a.Name);
				if (string.IsNullOrEmpty(nm) || !nameMatch(nm))
				{
					continue;
				}

				if (a.Slot >= 1 && a.Slot <= 120 && a.Slot < bestSlot)
				{
					bestSlot = a.Slot;
					slot = a.Slot;
				}
			}

			return slot > 0;
		}

		private static bool MatchShadowBolt(string n) =>
			ContainsAny(n, "shadow bolt", "стрела тьмы");

		private static bool MatchCorruption(string n) =>
			ContainsAny(n, "corruption", "порча");

		private static bool MatchImmolate(string n) =>
			ContainsAny(n, "immolate", "жертвенный огонь");

		private static bool MatchCoa(string n) =>
			ContainsAny(n, "curse of agony", "проклятие агонии");

		private static bool MatchFear(string n) =>
			ContainsAny(n, "fear", "страх") && !ContainsAny(n, "fel");

		private static bool MatchCow(string n) =>
			ContainsAny(n, "curse of weakness", "проклятие слабости");

		private static bool MatchLifeTap(string n) =>
			ContainsAny(n, "life tap", "жизнеотвод");

		private static bool MatchDemonSkinOrArmor(string n) =>
			ContainsAny(n, "demon skin", "demon armor", "fel armor", "шкура демона", "кожа демона", "броня скверны");

		private static bool MatchSummonVoidwalker(string n) =>
			ContainsAny(n, "summon voidwalker", "voidwalker", "призыв демона бездны", "демон бездны", "демона бездны");

		private static bool ContainsAny(string hay, params string[] needles)
		{
			if (string.IsNullOrEmpty(hay))
			{
				return false;
			}

			foreach (var nd in needles)
			{
				if (hay.IndexOf(nd, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return true;
				}
			}

			return false;
		}
	}
}
