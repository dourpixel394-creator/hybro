using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SpellFire.Primer;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Solutions.WarlockServices
{
	/// <summary>Сканирование основной панели (1–36) через Lua <c>GetActionInfo</c> для авто-маппинга слотов.</summary>
	internal static class WarlockActionBarReader
	{
		internal const int MaxBarSlotsToScan = 36;

		internal sealed class BarAction
		{
			public int Slot;
			public string Type;
			public int Id;
			public string Name;
		}

		internal static string BuildLuaScanBar()
		{
			return "sf_wb1=\"\"; local u=\"\"; "
				+ "for s=1," + MaxBarSlotsToScan + " do "
				+ "local texture,name,isActive,isMacro,spellId=GetActionInfo(s); "
				+ "if spellId and spellId>0 and (not isMacro) then "
				+ "local sn=select(1,GetSpellInfo(spellId)) or name or \"?\"; "
				+ "sn=string.gsub(sn or \"\",\"[;^]\",\" \"); "
				+ "sf_wb1=sf_wb1..u..s..\"^spell^\"..spellId..\"^\"..sn; u=\";\"; "
				+ "elseif isMacro then "
				+ "local nm=string.gsub(name or \"macro\",\"[;^]\",\" \"); "
				+ "sf_wb1=sf_wb1..u..s..\"^macro^0^\"..nm; u=\";\"; "
				+ "end end";
		}

		internal static List<BarAction> ParseBarPayload(string raw)
		{
			var list = new List<BarAction>();
			if (string.IsNullOrWhiteSpace(raw))
			{
				return list;
			}

			foreach (var piece in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
			{
				var parts = piece.Split('^');
				if (parts.Length < 4)
				{
					continue;
				}

				if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot))
				{
					continue;
				}

				var ty = (parts[1] ?? string.Empty).Trim().ToLowerInvariant();
				int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id);
				var nm = parts[3] ?? string.Empty;
				if (nm.Length > 120)
				{
					nm = nm.Substring(0, 120);
				}

				list.Add(new BarAction { Slot = slot, Type = ty, Id = id, Name = nm });
			}

			return list;
		}

		internal static List<BarAction> Scan(Client client)
		{
			if (client?.ControlInterface?.remoteControl == null)
			{
				return new List<BarAction>();
			}

			try
			{
				var raw = client.ExecLuaAndGetResult(BuildLuaScanBar(), "sf_wb1");
				if (string.IsNullOrEmpty(raw) || raw.Length > 8000)
				{
					return new List<BarAction>();
				}

				return ParseBarPayload(raw);
			}
			catch
			{
				return new List<BarAction>();
			}
		}

		internal static string SanitizeActionName(string s)
		{
			if (string.IsNullOrEmpty(s))
			{
				return string.Empty;
			}

			var t = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
			return t.Trim();
		}
	}
}
