using SpellFire.Well.Model;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Тонкий координатор для Launcher и <c>config.json</c>: держит только жизненный цикл <see cref="Solution"/> и делегирует
	/// весь сценарий в <see cref="NearestTargetInteractWork"/>.
	/// </summary>
	/// <remarks>
	/// Имя типа и сборка остаются прежними для обратной совместимости (whitelist в <see cref="Gui.SolutionTypeEntry"/>,
	/// полное имя в Resources/config.json). Реализация разнесена по partial <see cref="NearestTargetInteractWork"/>:
	/// <c>NearestTargetInteractWork.cs</c> (ядро), <c>NearestTargetInteractWork.WarlockCombat.cs</c>,
	/// <c>NearestTargetInteractWork.DeathCorpse.cs</c>,
	/// <c>NearestTargetInteractWork.Targeting.cs</c>, <c>NearestTargetInteractWork.WarlockServicesWiring.cs</c>.
	/// </remarks>
	public sealed class NearestTargetInteractSolution : Solution
	{
		private readonly NearestTargetInteractWork _work;

		/// <summary>Создаёт рабочий движок и включает решение (<see cref="Solution.Active"/>).</summary>
		public NearestTargetInteractSolution(Client client) : base(client)
		{
			_work = new NearestTargetInteractWork(client);
			Active = true;
		}

		/// <inheritdoc />
		public override void Tick() => _work.Tick();

		/// <summary>Останавливает решение и сбрасывает состояние цели у движка (после <see cref="Solution.Stop"/>).</summary>
		public override void Stop()
		{
			base.Stop();
			_work.OnAfterSolutionStop();
		}

		/// <summary>Снимает Lua-хуки квестов и освобождает nav-клиент.</summary>
		public override void Dispose() => _work.DisposeWork();
	}
}
