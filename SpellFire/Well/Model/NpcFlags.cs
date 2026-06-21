using System;

namespace SpellFire.Well.Model
{
	/// <summary>
	/// Биты UNIT_FIELD_NPC_FLAGS (3.3.5a), см. TrinityCore NPCFlags в UnitDefines.h.
	/// </summary>
	[Flags]
	public enum NpcFlags : UInt32
	{
		Gossip = 0x00000001,
		QuestGiver = 0x00000002,
		Trainer = 0x00000010,
		Vendor = 0x00000080,
		Innkeeper = 0x00010000,
		Banker = 0x00020000,
		FlightMaster = 0x00002000,
		SpiritHealer = 0x00004000,
		SpiritGuide = 0x00008000,
		Battlemaster = 0x00100000,
		Auctioneer = 0x00200000,
		StableMaster = 0x00400000,
		GuildBanker = 0x00800000,
		SpellClick = 0x01000000,
		Mailbox = 0x04000000,
	}

	/// <summary>
	/// Эвристика «похож на квестодателя для автоподхода» по флагам NPC.
	/// Жёстко требуем флаг <see cref="NpcFlags.QuestGiver"/> — сам флаг <see cref="NpcFlags.Gossip"/>
	/// есть у большинства NPC (вендоры, трактирщики, таксисты, банкиры) и квестодателя НЕ выделяет.
	/// </summary>
	public static class NpcFlagsQuestPickup
	{
		// Флаги «чистого сервиса», даже если NPC случайно помечен QuestGiver — клик откроет сервис-UI, а не диалог квеста.
		// Тестировано на 3.3.5a: укротители грифонов / wind-rider master / battlemaster, имеющие QuestGiver-флаг,
		// при правом клике всё равно открывают свой сервис, а не quest-frame.
		private const NpcFlags HardServiceExclusion =
			NpcFlags.FlightMaster
			| NpcFlags.Battlemaster
			| NpcFlags.Auctioneer
			| NpcFlags.Banker
			| NpcFlags.Mailbox
			| NpcFlags.GuildBanker
			| NpcFlags.SpiritHealer
			| NpcFlags.SpiritGuide
			| NpcFlags.StableMaster;

		public static bool IsCandidateForNearbyQuestPickup(UInt32 raw)
		{
			var f = (NpcFlags)raw;

			// Без флага QuestGiver — это просто болтливый NPC (gossip), не квестодатель.
			if ((f & NpcFlags.QuestGiver) == 0)
			{
				return false;
			}

			// Сервисные NPC (таксисты, batlemaster и т.п.) даже с QG-флагом открывают свой сервис, не квест.
			if ((f & HardServiceExclusion) != 0)
			{
				return false;
			}

			return true;
		}
	}
}
