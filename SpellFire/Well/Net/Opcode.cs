using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SpellFire.Well.Net
{
	public class Opcode
	{
		public const UInt16 CMSG_CAST_SPELL = 0x12E;
		public const UInt16 MSG_RAID_TARGET_UPDATE = 0x321;

		/// <summary>SMSG_GAME_OBJECT_CUSTOM_ANIM (3.3.5a 12340) — анимация поплавка при поклёвке</summary>
		public const UInt16 SMSG_GAME_OBJECT_CUSTOM_ANIM = 0x2EA;
	}
}
