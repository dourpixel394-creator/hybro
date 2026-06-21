using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SpellFire.Primer.Gui
{
	public class ProcessEntry
	{
		private Process process;

		public ProcessEntry(Process process)
		{
			this.process = process;
		}

		public Process GetProcess()
		{
			return process;
		}

		public static IEnumerable<ProcessEntry> GetRunningWoWProcessess()
		{
			var allowedProcessNames = new[] { "WoW", "run" };
			var allowedWindowTitles = new[] { "World of Warcraft", "Sirus" };

			return Process
				.GetProcesses()
				.Where(process => allowedProcessNames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase))
				.Where(process =>
				{
					var windowTitle = process.MainWindowTitle ?? string.Empty;
					if (string.IsNullOrWhiteSpace(windowTitle))
					{
						return true;
					}

					return allowedWindowTitles.Any(title =>
						windowTitle.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0);
				})
				.Select(wowProcess => new ProcessEntry(wowProcess));
		}

		public override string ToString()
		{
			return $"pid: {process.Id}";
		}
	}
}
