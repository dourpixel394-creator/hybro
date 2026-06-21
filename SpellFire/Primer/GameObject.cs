using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SpellFire.Well.Model;
using SpellFire.Well.Util;

namespace SpellFire.Primer
{
	public class GameObject : MemoryMappedObject
	{
		public GameObject(Memory memory, IntPtr address) : base(memory, address) { }

		private IntPtr GetUnitInfoOrZero()
		{
			if (address == IntPtr.Zero)
			{
				return IntPtr.Zero;
			}

			IntPtr unitInfo = memory.ReadPointer32(address + Offset.Info);
			return unitInfo;
		}

		public Int64 GUID => address == IntPtr.Zero ? 0L : memory.ReadInt64(address + Offset.GUID);

		public UInt32 EntryID
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return (UInt32)memory.ReadInt32(unitInfo + Offset.EntryID);
			}
		}

		public GameObjectType Type => memory.ReadStruct<GameObjectType>(address + Offset.Type);

		public string WorldObjectName
		{
			get
			{
				if (address == IntPtr.Zero)
				{
					return string.Empty;
				}

				IntPtr p1 = memory.ReadPointer32(address + 0x1A4);
				if (p1 == IntPtr.Zero)
				{
					return string.Empty;
				}

				IntPtr p2 = memory.ReadPointer32(p1 + 0x90);
				if (p2 == IntPtr.Zero)
				{
					return string.Empty;
				}

				return memory.ReadString(p2);
			}
		}

		public Int32 CastingSpellId => address == IntPtr.Zero ? 0 : memory.ReadInt32(address + Offset.CastingSpellId);
		public Int32 ChannelSpellId => address == IntPtr.Zero ? 0 : memory.ReadInt32(address + Offset.ChannelSpellId);

		public IEnumerable<Aura> Auras
		{
			get
			{
				if (address == IntPtr.Zero)
				{
					return Enumerable.Empty<Aura>();
				}

				IntPtr auraTableBase;
				Int32 auraTableCapacity = memory.ReadInt32(address + Offset.AuraTableCapacity1);
				if (auraTableCapacity == -1)
				{
					auraTableCapacity = memory.ReadInt32(address + Offset.AuraTableCapacity2);
					auraTableBase = memory.ReadPointer32(address + Offset.AuraTableBase2);
				}
				else
				{
					auraTableBase = address + Offset.AuraTableBase1;
				}

				if (auraTableCapacity <= 0 || auraTableBase == IntPtr.Zero)
				{
					return Enumerable.Empty<Aura>();
				}

				Aura[] auras = new Aura[auraTableCapacity];
				for (int i = 0; i < auraTableCapacity; i++)
				{
					auras[i] = memory.ReadStruct<Aura>(auraTableBase + (i * Marshal.SizeOf<Aura>()));
				}

				return auras;
			}
		}

		public CreatureType UnitType
		{
			get
			{
				IntPtr creatureEntryAddress = memory.ReadPointer32(address + Offset.CreatureEntryAddress);
				if (creatureEntryAddress != IntPtr.Zero)
				{
					return memory.ReadStruct<CreatureType>(creatureEntryAddress + Offset.CreatureType);
				}
				else
				{
					return CreatureType.Unknown;
				}
			}
		}

		public UnitClass UnitClass
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return UnitClass.Unknown;
				}

				/* Unit class is 2nd byte in UnitBytes0 */
				return memory.ReadStruct<UnitClass>(unitInfo + Offset.UnitBytes0 + 1);
			}
		}

		public Int64 TargetGUID
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt64(unitInfo + Offset.TargetGUID);
			}
		}

		public Int32 Health
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt32(unitInfo + Offset.Health);
			}
		}

		public Int32 HealthPct
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				Int32 currentHealth = memory.ReadInt32(unitInfo + Offset.Health);
				Int32 maxHealth = memory.ReadInt32(unitInfo + Offset.MaxHealth);
				if (maxHealth <= 0)
				{
					return 0;
				}

				return (currentHealth * 100) / maxHealth;
			}
		}

		public Int32 MaxHealth
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt32(unitInfo + Offset.MaxHealth);
			}
		}

		/// <summary>UNIT_FIELD_NPC_FLAGS из дескриптора юнита (3.3.5a).</summary>
		public UInt32 UnitNpcFlags
		{
			get
			{
				IntPtr unitInfo = memory.ReadPointer32(address + Offset.Info);
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return unchecked((UInt32)memory.ReadInt32(unitInfo + Offset.UnitNpcFlags));
			}
		}

		public Int32 Rage
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				int current = memory.ReadInt32(unitInfo + Offset.Power2);
				int max = memory.ReadInt32(unitInfo + Offset.MaxPower2);
				if (max <= 0)
				{
					return 0;
				}

				return (current * 100) / max;
			}
		}

		public Int32 Focus
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				int current = memory.ReadInt32(unitInfo + Offset.Power3);
				int max = memory.ReadInt32(unitInfo + Offset.MaxPower3);
				if (max <= 0)
				{
					return 0;
				}

				return (current * 100) / max;
			}
		}

		public Int32 Energy
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				int current = memory.ReadInt32(unitInfo + Offset.Power4);
				int max = memory.ReadInt32(unitInfo + Offset.MaxPower4);
				if (max <= 0)
				{
					return 0;
				}

				return (current * 100) / max;
			}
		}

		public Int32 ManaPct
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				int currentMana = memory.ReadInt32(unitInfo + Offset.Power1);
				int maxMana = memory.ReadInt32(unitInfo + Offset.MaxPower1);

				return maxMana != 0 ? (currentMana * 100) / maxMana : -1;
			}
		}

		public Int32 MaxMana
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt32(unitInfo + Offset.MaxPower1);
			}
		}

		public Int32 RunicPower
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt32(unitInfo + Offset.Power7) / 10;
			}
		}

		public float Rotation
		{
			get
			{
				if (address == IntPtr.Zero)
				{
					return 0f;
				}

				return BitConverter.ToSingle(memory.Read(address + Offset.Rotation, sizeof(float)), 0);
			}
		}

		public Int64 SummonedGuid
		{
			get
			{
				IntPtr unitInfo = GetUnitInfoOrZero();
				if (unitInfo == IntPtr.Zero)
				{
					return 0;
				}

				return memory.ReadInt64(unitInfo + Offset.SummonedGuid);
			}
		}

		public bool IsCastingOrChanneling() 
		{
			return this.CastingSpellId != 0 || this.ChannelSpellId != 0;
		}
		public Vector3 Coordinates =>
			address == IntPtr.Zero ? Vector3.Zero : memory.ReadStruct<Vector3>(address + Offset.PositionX);
		public float GetDistance(GameObject other)
		{
			return (this.Coordinates - other.Coordinates).Length();
		}
		public bool IsMoving()
		{
			if (address == IntPtr.Zero)
			{
				return false;
			}

			IntPtr movInfo = memory.ReadPointer32(address + 216);
			if (movInfo == IntPtr.Zero)
			{
				return false;
			}

			return memory.ReadInt32(movInfo + 96) != 0;
		}

		public bool IsLootable()
		{
			IntPtr unitInfo = GetUnitInfoOrZero();
			if (unitInfo == IntPtr.Zero)
			{
				return false;
			}

			Int32 flags = memory.ReadInt32(unitInfo + Offset.DynamicFlags);
			return (flags & (byte)DynamicUnitFlags.Lootable) != 0;
		}

		public bool IsTaggedByOther()
		{
			IntPtr unitInfo = GetUnitInfoOrZero();
			if (unitInfo == IntPtr.Zero)
			{
				return false;
			}

			Int32 flags = memory.ReadInt32(unitInfo + Offset.DynamicFlags);
			return (flags & (byte)DynamicUnitFlags.TaggedByOther) != 0;
		}

		public bool IsMounted()
		{
			IntPtr unitInfo = GetUnitInfoOrZero();
			if (unitInfo == IntPtr.Zero)
			{
				return false;
			}

			return memory.ReadInt32(unitInfo + Offset.MountDisplayID) > 0;
		}

		public bool IsInCombat()
		{
			IntPtr unitInfo = GetUnitInfoOrZero();
			if (unitInfo == IntPtr.Zero)
			{
				return false;
			}

			Int32 flags = memory.ReadInt32(unitInfo + Offset.Flags);
			return (flags & (int)UnitFlags.IsInCombat) != 0;
		}

		public bool IsAutoAttacking()
		{
			return address != IntPtr.Zero && memory.ReadInt32(address + Offset.IsAutoAttacking) != 0;
		}
	}
}
