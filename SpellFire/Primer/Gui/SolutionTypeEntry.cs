using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using SpellFire.Primer.Solutions;

namespace SpellFire.Primer.Gui
{
	public class SolutionTypeEntry
	{
		// Белый список решений, которые показываем в GUI для повседневного использования.
		// Остальные (тестовые/экспериментальные) скрываем, чтобы не запустить их случайно.
		private static readonly HashSet<string> AllowedSolutionNames = new HashSet<string>
		{
			"NearestTargetInteractSolution",
			"AutoLooter",
			"Fishing",
		};

		private Type type;

		private SolutionTypeEntry(Type type)
		{
			this.type = type;
		}
		public Type GetSolutionType()
		{
			return type;
		}

		public static IEnumerable<SolutionTypeEntry> GetSolutionTypes()
		{
			Type solutionBaseType = typeof(Solution);

			return Assembly
				.GetExecutingAssembly()
				.GetTypes()
				.Where(type =>
					type.IsPublic
					&& type.IsSubclassOf(solutionBaseType)
					&& type.IsClass
					&& !type.IsAbstract
					&& !type.IsSubclassOf(typeof(MultiboxSolution))
					&& AllowedSolutionNames.Contains(type.Name)
					)
				.Select(solutionType => new SolutionTypeEntry(solutionType));
		}

		public override string ToString()
		{
			// ищем статическое поле Version
			string ver = "";
			try
			{
				var f = type.GetField("Version", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
				if (f != null)
				{
					var v = f.GetValue(null);
					if (v != null) ver = $" ({v})";
				}
			}
			catch { }
			return type.Name + ver;
		}
	}
}
