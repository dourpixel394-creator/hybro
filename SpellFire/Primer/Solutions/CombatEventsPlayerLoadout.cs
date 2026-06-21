using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using SpellFire.Primer;
using SpellFire.Primer.Solutions.WarlockServices;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Снимок панели и ожидаемых слотов из <see cref="WarlockCombatLearningConfig"/> для LLM / Python (событие <c>player_loadout</c>).
	/// </summary>
	internal static class CombatEventsPlayerLoadout
	{
		private const int MaxPayloadChars = 6000;

		public static void TryLogWarlock(
			Client client,
			WarlockCombatLearningConfig cfg,
			Func<string> tacticVersion)
		{
			if (!CombatEventsJsonl.IsReady || client?.Player == null || cfg == null)
			{
				return;
			}

			try
			{
				int level = ParseLuaIntSafe(client, "sf_pvl=(UnitLevel('player') or 0); sf_pvl", "sf_pvl", 0);
				var raw = client.ExecLuaAndGetResult(WarlockActionBarReader.BuildLuaScanBar(), "sf_wb1");
				if (string.IsNullOrEmpty(raw) || raw.Length > MaxPayloadChars)
				{
					raw = string.Empty;
				}

				var actions = WarlockActionBarReader.ParseBarPayload(raw);
				var tactic = tacticVersion != null ? tacticVersion() : string.Empty;
				CombatEventsJsonl.Log("player_loadout", client, null, 0f, tactic, o =>
				{
					o["reason"] = "warlock_action_bar_and_config_slots";
					if (o["player"] is JObject pj)
					{
						pj["level"] = level;
					}

					o["barSlotMax"] = WarlockActionBarReader.MaxBarSlotsToScan;
					o["actionsOnBar"] = BuildActionsArray(actions);
					o["warlockConfigSlotHints"] = BuildConfigSlotHints(cfg);
					o["warlockConfigResolved"] = BuildResolvedSlots(cfg, actions);
				});
			}
			catch
			{
			}
		}

		private static JArray BuildActionsArray(List<WarlockActionBarReader.BarAction> actions)
		{
			var arr = new JArray();
			foreach (var a in actions.OrderBy(x => x.Slot))
			{
				arr.Add(new JObject
				{
					["slot"] = a.Slot,
					["type"] = a.Type,
					["id"] = a.Id,
					["name"] = a.Name
				});
			}

			return arr;
		}

		private static JObject BuildConfigSlotHints(WarlockCombatLearningConfig c)
		{
			var o = new JObject
			{
				["slotDemonSkin"] = c.SlotDemonSkin,
				["slotAttack"] = c.SlotAttack,
				["slotLifeTap"] = c.SlotLifeTap,
				["slotCoa"] = c.SlotCoa,
				["slotCorruption"] = c.SlotCorruption,
				["slotImmolate"] = c.SlotImmolate,
				["slotShadowBolt"] = c.SlotShadowBolt,
				["slotFear"] = c.SlotFear,
				["slotCow"] = c.SlotCow,
				["slotSummonVoidwalker"] = c.SlotSummonVoidwalker
			};
			o["offensiveSlots"] = JArray.FromObject(c.OffensiveSlots ?? Array.Empty<int>());
			return o;
		}

		private static JObject BuildResolvedSlots(WarlockCombatLearningConfig c, List<WarlockActionBarReader.BarAction> actions)
		{
			var bySlot = actions.ToDictionary(x => x.Slot, x => x);
			var o = new JObject();
			AddResolved(bySlot, o, "demon_skin", c.SlotDemonSkin);
			AddResolved(bySlot, o, "attack", c.SlotAttack);
			AddResolved(bySlot, o, "life_tap", c.SlotLifeTap);
			AddResolved(bySlot, o, "coa", c.SlotCoa);
			AddResolved(bySlot, o, "corruption", c.SlotCorruption);
			AddResolved(bySlot, o, "immolate", c.SlotImmolate);
			AddResolved(bySlot, o, "shadow_bolt", c.SlotShadowBolt);
			AddResolved(bySlot, o, "fear", c.SlotFear);
			AddResolved(bySlot, o, "cow", c.SlotCow);
			AddResolved(bySlot, o, "summon_voidwalker", c.SlotSummonVoidwalker);
			return o;
		}

		private static void AddResolved(Dictionary<int, WarlockActionBarReader.BarAction> bySlot, JObject root, string key, int slot)
		{
			var jo = new JObject { ["configSlot"] = slot };
			if (bySlot.TryGetValue(slot, out var act))
			{
				jo["onBarType"] = act.Type;
				jo["onBarId"] = act.Id;
				jo["onBarName"] = act.Name;
			}
			else
			{
				jo["onBarType"] = "empty";
			}

			root[key] = jo;
		}

		private static int ParseLuaIntSafe(Client client, string script, string resultVar, int fallback)
		{
			if (client?.Player == null)
			{
				return fallback;
			}

			try
			{
				var s = client.ExecLuaAndGetResult(script, resultVar);
				if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
				{
					return v;
				}
			}
			catch
			{
			}

			return fallback;
		}
	}
}
