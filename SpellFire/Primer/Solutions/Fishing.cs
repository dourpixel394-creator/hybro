using SpellFire.Well.Controller;
using SpellFire.Well.Model;
using SpellFire.Well.Util;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Рыбалка для WoW 3.3.5a (build 12340).
	/// Заброс: Spell_C__CastSpell + Spell_C__HandleTerrainClick.
	/// Детект поклёвки: звуковой детектор (HTTP :47777).
	/// Подсечка: многоуровневая — UseAction / SpellStopCasting / InteractUnit.
	/// </summary>
	public class Fishing : Solution
	{
		private const int FishingSpellID = 7620;
		private const float MaxBobberDistance = 22f;
		private const int BiteTimeoutMs = 14000;
		private const int MaxFailedFishes = 5;
		private const int MaxPullTicks = 15;           // максимум попыток подсечки
		private const int PullRetryIntervalMs = 250;    // интервал между попытками

		/* звуковой детектор поклёвки (HTTP) */
		private const string SoundDetectorUrl = "http://127.0.0.1:47777";
		private const int SoundPollIntervalMs = 150;
		private const int BiteResultValidMs = 2000;

		private volatile bool _biteDetectedFlag = false;
		private DateTime _biteDetectedAt = DateTime.MinValue;
		private Thread _bitePollerThread = null;
		private volatile bool _bitePollerRunning = false;

		private static readonly HttpClient httpClient = new HttpClient
		{
			Timeout = TimeSpan.FromMilliseconds(300)
		};

		// -------- стейт-машина --------
		private enum FishState
		{
			Idle,
			EquipPole,
			CastSpell,
			WaitingBobber,
			WaitingBite,
			Pulling,
			Looting,
			Cooldown
		}

		private FishState state = FishState.Idle;
		private DateTime stateEnteredAt = DateTime.MinValue;
		private long activeBobberGuid = 0;
		private Vector3 castTarget = Vector3.Zero;

		private int consecutiveFails = 0;
		private readonly Queue<long> recentBobbers = new Queue<long>();
		private const int RecentBobberLimit = 5;
		private int biteCounter = 0;
		private int lootCounter = 0;
		private DateTime bitePollDeadline = DateTime.MinValue;
		private DateTime bobberWaitDeadline = DateTime.MinValue;

		// переменные для стейта Pulling
		private int pullTickCount = 0;
		private DateTime lastPullAttemptAt = DateTime.MinValue;
		private int fishingActionSlot = 0; // слот Fishing на панели

		public Fishing(Client me) : base(me)
		{
			Active = true;
			state = FishState.Idle;
			stateEnteredAt = DateTime.Now;

			/* запускаем фоновый опрос звукового детектора */
			_bitePollerRunning = true;
			_bitePollerThread = new Thread(BitePollerLoop)
			{
				IsBackground = true,
				Name = "FishingBitePoller"
			};
			_bitePollerThread.Start();

			Console.WriteLine("[Fishing v5.0] Initialized. UseAction-based hook.");
		}

		/// <summary>
		/// Фоновый поток: опрашивает HTTP-детектор каждые SoundPollIntervalMs.
		/// Не блокирует главный поток WoW.
		/// </summary>
		private void BitePollerLoop()
		{
			while (_bitePollerRunning)
			{
				try
				{
					var response = httpClient.GetAsync($"{SoundDetectorUrl}/bite").GetAwaiter().GetResult();
					if (response.IsSuccessStatusCode)
					{
						string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
						using (var ms = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)))
						{
							var serializer = new DataContractJsonSerializer(typeof(BiteResponse));
							var biteResp = (BiteResponse)serializer.ReadObject(ms);
							if (biteResp.bite)
							{
								_biteDetectedFlag = true;
								_biteDetectedAt = DateTime.Now;
							}
						}
					}
				}
				catch
				{
					// детектор не запущен
				}

				Thread.Sleep(SoundPollIntervalMs);
			}
		}

		/// <summary>
		/// Tick вызывается каждый кадр из EndScene patch.
		/// Не блокируем поток! Работаем через стейт-машину и DateTime.
		/// </summary>
		public override void Tick()
		{
			if (!me.GetObjectMgrAndPlayer())
				return;
			if (me.Player == null || me.ObjectManager == null)
				return;
			if (me.ControlInterface?.remoteControl == null)
				return;

			if (consecutiveFails >= MaxFailedFishes)
			{
				Console.WriteLine($"[Fishing] {MaxFailedFishes} fails. Stopping.");
				Active = false;
				return;
			}

			if (!SpellInSpellbook(FishingSpellID))
			{
				Console.WriteLine($"[Fishing] Spell {FishingSpellID} not known. Stopping.");
				Active = false;
				return;
			}

			switch (state)
			{
				case FishState.Idle:
					TransitionTo(FishState.EquipPole);
					break;

				case FishState.EquipPole:
					if (!WeHaveFishingPoleEquipped())
					{
						EquipFishingPole();
						TransitionTo(FishState.Cooldown, 1500);
					}
					else
					{
						TransitionTo(FishState.CastSpell);
					}
					break;

				case FishState.CastSpell:
					CastFishingRod();
					bobberWaitDeadline = DateTime.Now.AddMilliseconds(4000);
					TransitionTo(FishState.WaitingBobber);
					break;

				case FishState.WaitingBobber:
				{
					GameObject bobber = FindBobber();
					if (bobber != null)
					{
						activeBobberGuid = bobber.GUID;
						Console.WriteLine($"[Fishing] Bobber: 0x{activeBobberGuid:X}");
						bitePollDeadline = DateTime.Now.AddMilliseconds(BiteTimeoutMs);
						TransitionTo(FishState.WaitingBite);
					}
					else if (DateTime.Now > bobberWaitDeadline)
					{
						consecutiveFails++;
						Console.WriteLine($"[Fishing] No bobber (fail {consecutiveFails}/{MaxFailedFishes})");
						TransitionTo(FishState.Cooldown, 2000);
					}
					break;
				}

				case FishState.WaitingBite:
				{
					bool biteDetected = CheckSoundBite();

					if (biteDetected)
					{
						Console.WriteLine("[Fishing] !!! BITE DETECTED via sound !!!");
						biteCounter++;
						// задержка перед подсечкой (человеческая реакция)
						TransitionTo(FishState.Pulling, new Random().Next(400, 800));
					}
					else if (DateTime.Now > bitePollDeadline)
					{
						recentBobbers.Enqueue(activeBobberGuid);
						while (recentBobbers.Count > RecentBobberLimit)
							recentBobbers.Dequeue();
						activeBobberGuid = 0;
						consecutiveFails++;
						Console.WriteLine($"[Fishing] No bite in {BiteTimeoutMs}ms (fail {consecutiveFails}/{MaxFailedFishes})");
						TransitionTo(FishState.Cooldown, 500);
					}
					break;
				}

				case FishState.Pulling:
				{
					/* ============================================================
					 * СТЕЙТ PULLING — повторяем попытки подсечки несколько тиков!
					 * 
					 * В WoW 3.3.5a самый надёжный метод:
					 *   1. UseAction(slot) — повторный каст рыбалки = подсечка
					 *   2. SpellStopCasting() — нативный хук
					 *   3. InteractUnit на поплавок через thisCall
					 *   4. ClickToMove(Loot) на GUID поплавка
					 * ============================================================ */
					double elapsedSinceState = (DateTime.Now - stateEnteredAt).TotalMilliseconds;
					double elapsedSinceLastPull = (DateTime.Now - lastPullAttemptAt).TotalMilliseconds;

					// ждём первый интервал (random 400-800ms задержка реакции)
					if (elapsedSinceState < cooldownDurationMs)
						break;

					// делаем попытки с интервалом PullRetryIntervalMs
					if (elapsedSinceLastPull < PullRetryIntervalMs)
						break;

					if (pullTickCount < MaxPullTicks)
					{
						lastPullAttemptAt = DateTime.Now;
						pullTickCount++;

						// находим боббер
						GameObject bobber = FindBobber();
						long guid = (bobber != null) ? bobber.GUID : activeBobberGuid;

						Console.WriteLine($"[Fishing] Pull attempt #{pullTickCount}/{MaxPullTicks}...");

						bool hooked = TryHookFish(guid);

						if (hooked)
						{
							Console.WriteLine($"[Fishing] HOOKED! (attempt #{pullTickCount})");
							TransitionTo(FishState.Looting, 400);
						}

						// если не захукали — продолжаем пытаться
					}
					else
					{
						// исчерпали попытки — считаем фейлом
						Console.WriteLine($"[Fishing] Pull failed after {MaxPullTicks} attempts.");
						recentBobbers.Enqueue(activeBobberGuid);
						while (recentBobbers.Count > RecentBobberLimit)
							recentBobbers.Dequeue();
						activeBobberGuid = 0;
						consecutiveFails++;
						TransitionTo(FishState.Cooldown, 500);
					}
					break;
				}

				case FishState.Looting:
				{
					LootFish();
					consecutiveFails = 0;
					lootCounter++;
					Console.WriteLine($"[Fishing] OK! Stats: {lootCounter} looted, {biteCounter} bites.");
					recentBobbers.Enqueue(activeBobberGuid);
					while (recentBobbers.Count > RecentBobberLimit)
						recentBobbers.Dequeue();
					activeBobberGuid = 0;
					TransitionTo(FishState.Cooldown, new Random().Next(800, 1800));
					break;
				}

				case FishState.Cooldown:
					if (DateTime.Now > stateEnteredAt.AddMilliseconds(cooldownDurationMs))
						TransitionTo(FishState.CastSpell);
					break;
			}
		}

		private double cooldownDurationMs = 0;

		private void TransitionTo(FishState newState, double cooldownMs = 0)
		{
			state = newState;
			stateEnteredAt = DateTime.Now;
			cooldownDurationMs = cooldownMs;

			// сбрасываем счётчики Pulling при входе в стейт
			if (newState == FishState.Pulling)
			{
				pullTickCount = 0;
				lastPullAttemptAt = DateTime.MinValue;
				// кешируем слот Fishing на панели
				fishingActionSlot = FindFishingActionSlot();
			}
		}

		// ------------------------------------------------------------------
		//  ЗАБРОС УДОЧКИ
		// ------------------------------------------------------------------
		private void CastFishingRod()
		{
			try
			{
				me.ExecLua("SpellStopCasting()");

				Vector3 pos = me.Player.Coordinates;
				float facing = me.Player.Rotation;
				castTarget = new Vector3(
					pos.x + 15f * (float)Math.Cos(facing),
					pos.y + 15f * (float)Math.Sin(facing),
					pos.z);

				bool castOk = me.ControlInterface.remoteControl.Spell_C__CastSpell(
					FishingSpellID, IntPtr.Zero, 0, false);
				Console.WriteLine($"[Fishing] CastSpell({FishingSpellID}) -> {castOk}");

				var terrainClick = new TerrainClick
				{
					GUID = 0,
					Coordinates = castTarget
				};
				bool clickOk = me.ControlInterface.remoteControl.Spell_C__HandleTerrainClick(ref terrainClick);
				Console.WriteLine($"[Fishing] TerrainClick -> {clickOk}");
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[Fishing] Cast error: {ex.Message}");
			}
		}

		// ------------------------------------------------------------------
		//  ПОИСК ПОПЛАВКА
		// ------------------------------------------------------------------
		private GameObject FindBobber()
		{
			if (me.Player == null || me.ObjectManager == null)
				return null;

			Vector3 playerPos = me.Player.Coordinates;

			foreach (var obj in me.ObjectManager)
			{
				if (obj == null) continue;
				if (obj.Type != GameObjectType.GameWorldObject) continue;
				if (obj.GUID == 0) continue;

				float dist = playerPos.Distance(obj.Coordinates);
				if (dist > MaxBobberDistance) continue;
				if (recentBobbers.Contains(obj.GUID)) continue;

				return obj;
			}
			return null;
		}

		// ------------------------------------------------------------------
		//  ЗВУКОВОЙ ДЕТЕКТОР
		// ------------------------------------------------------------------
		private bool CheckSoundBite()
		{
			if (!_biteDetectedFlag)
				return false;

			if ((DateTime.Now - _biteDetectedAt).TotalMilliseconds > BiteResultValidMs)
			{
				_biteDetectedFlag = false;
				return false;
			}

			_biteDetectedFlag = false;
			return true;
		}

		[System.Runtime.Serialization.DataContract]
		private class BiteResponse
		{
			[System.Runtime.Serialization.DataMember(Name = "bite")]
			public bool bite { get; set; }
		}

		// ------------------------------------------------------------------
		//  ПОИСК СЛОТА FISHING НА ПАНЕЛИ
		// ------------------------------------------------------------------
		private int FindFishingActionSlot()
		{
			try
			{
				string result = me.ExecLuaAndGetResult(@"
					for i = 1, 120 do
						local spellName, _, _, _, _, _, spellId = GetActionInfo(i)
						if spellId == 7620 then
							res = tostring(i)
							return
						end
					end
					res = '0'
				", "res");
				int.TryParse(result, out int slot);
				return slot;
			}
			catch
			{
				return 0;
			}
		}

		// ------------------------------------------------------------------
		//  ПОДСЕЧКА — многоуровневая, вызывается многократно из стейта Pulling
		//
		//  Метод #1 (САМЫЙ НАДЁЖНЫЙ): UseAction(slot) — повторный каст
		//           рыбалки, который в 3.3.5a = подсечка. Это стандартный
		//           макрос для авторыбалки.
		//  Метод #2: SpellStopCasting() — нативный хук подсечки.
		//  Метод #3: Spell_C__CastSpell(FishingSpellID) — ещё один каст,
		//           который при активном поплавке = подсечка.
		//  Метод #4: InteractUnit(thisCall) на GameObject поплавка.
		//  Метод #5: ClickToMove(Loot) на GUID поплавка.
		//
		//  Возвращает true если есть признаки что рыба захукана.
		// ------------------------------------------------------------------
		private bool TryHookFish(long bobberGuid)
		{
			try
			{
				if (me.Player == null)
					return false;

				// Находим поплавок
				GameObject bobber = null;
				if (bobberGuid != 0)
				{
					foreach (var obj in me.ObjectManager)
					{
						if (obj != null && obj.GUID == bobberGuid)
						{
							bobber = obj;
							break;
						}
					}
				}

				// ---- Метод #1: UseAction (слот Fishing) ----
				// Это САМЫЙ надёжный способ в WoW 3.3.5a.
				// Когда рыбалка активна и клюёт, UseAction на Fishing
				// автоматически подсекает и вылавливает рыбу.
				if (pullTickCount == 1 || pullTickCount == 4 || pullTickCount == 8 || pullTickCount == 12)
				{
					Console.WriteLine($"[Fishing]   Method #1: UseAction(fishingSlot={fishingActionSlot})");
					if (fishingActionSlot > 0)
					{
						me.ExecLua($"UseAction({fishingActionSlot})");
						Console.WriteLine($"[Fishing]   -> UseAction({fishingActionSlot}) sent");
					}
					else
					{
						// fallback: ищем слот сейчас
						int slot = FindFishingActionSlot();
						if (slot > 0)
						{
							fishingActionSlot = slot;
							me.ExecLua($"UseAction({slot})");
							Console.WriteLine($"[Fishing]   -> UseAction({slot}) sent (found on the fly)");
						}
					}

					// проверяем: пропал ли поплавок? (значит захукали)
					if (bobberGuid != 0 && !IsBobberStillThere(bobberGuid))
					{
						Console.WriteLine("[Fishing]   Bobber disappeared -> HOOKED via UseAction!");
						return true;
					}
				}

				// ---- Метод #2: SpellStopCasting ----
				// В 3.3.5a SpellStopCasting при активной рыбалке = подсечка.
				if (pullTickCount == 2 || pullTickCount == 6 || pullTickCount == 10 || pullTickCount == 14)
				{
					Console.WriteLine("[Fishing]   Method #2: SpellStopCasting()");
					me.ExecLua("SpellStopCasting()");
					Console.WriteLine("[Fishing]   -> SpellStopCasting sent");

					if (bobberGuid != 0 && !IsBobberStillThere(bobberGuid))
					{
						Console.WriteLine("[Fishing]   Bobber disappeared -> HOOKED via SpellStopCasting!");
						return true;
					}
				}

				// ---- Метод #3: Spell_C__CastSpell повторно ----
				if (pullTickCount == 3 || pullTickCount == 7 || pullTickCount == 11)
				{
					Console.WriteLine("[Fishing]   Method #3: Spell_C__CastSpell(7620)");
					me.ControlInterface.remoteControl.Spell_C__CastSpell(
						FishingSpellID, IntPtr.Zero, 0, false);
					Console.WriteLine("[Fishing]   -> Spell_C__CastSpell sent");

					if (bobberGuid != 0 && !IsBobberStillThere(bobberGuid))
					{
						Console.WriteLine("[Fishing]   Bobber disappeared -> HOOKED via CastSpell!");
						return true;
					}
				}

				// ---- Метод #4: InteractUnit на поплавок ----
				if (bobber != null && (pullTickCount == 5 || pullTickCount == 9 || pullTickCount == 13))
				{
					Console.WriteLine($"[Fishing]   Method #4: InteractUnit on bobber 0x{bobberGuid:X}");
					var interactResult = me.ControlInterface.remoteControl.InteractUnit(bobber.GetAddress());
					Console.WriteLine($"[Fishing]   -> InteractUnit = {interactResult}");

					if (bobberGuid != 0 && !IsBobberStillThere(bobberGuid))
					{
						Console.WriteLine("[Fishing]   Bobber disappeared -> HOOKED via InteractUnit!");
						return true;
					}
				}

				// ---- Метод #5: ClickToMove(Loot) ----
				if (bobber != null && (pullTickCount == 6 || pullTickCount == 12))
				{
					Console.WriteLine("[Fishing]   Method #5: ClickToMove(Loot)");
					var guidVal = bobberGuid;
					var bobberPos = bobber.Coordinates;
					var playerPtr = me.Player.GetAddress();
					if (playerPtr != IntPtr.Zero)
					{
						me.ControlInterface.remoteControl.CGPlayer_C__ClickToMove(
							playerPtr,
							SpellFire.Well.Model.ClickToMoveType.Loot,
							ref guidVal,
							ref bobberPos,
							0.5f);
						Console.WriteLine("[Fishing]   -> ClickToMove(Loot) sent");
					}
				}

				// проверяем пропал ли поплавок после всех методов
				if (bobberGuid != 0 && !IsBobberStillThere(bobberGuid))
				{
					Console.WriteLine("[Fishing]   Bobber disappeared after methods -> HOOKED!");
					return true;
				}

				return false;
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[Fishing] TryHookFish error: {ex.Message}");
				return false;
			}
		}

		/// <summary>
		/// Проверяет, существует ли ещё поплавок с заданным GUID в ObjectManager.
		/// </summary>
		private bool IsBobberStillThere(long guid)
		{
			foreach (var obj in me.ObjectManager)
			{
				if (obj != null && obj.GUID == guid)
					return true;
			}
			return false;
		}

		// ------------------------------------------------------------------
		//  ЛУТ
		// ------------------------------------------------------------------
		private void LootFish()
		{
			try
			{
				me.ExecLua(@"
					if GetNumLootItems() > 0 then
						for i = GetNumLootItems(), 1, -1 do
							LootSlot(i)
						end
					end
					CloseLoot()
				");
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[Fishing] Loot error: {ex.Message}");
			}
		}

		// ------------------------------------------------------------------
		//  УДОЧКА
		// ------------------------------------------------------------------
		private bool WeHaveFishingPoleEquipped()
		{
			string result = me.ExecLuaAndGetResult(
				"local _,_,_,_,_,_,itemType = GetItemInfo(GetInventoryItemID('player',16)); if itemType then res = itemType else res = '' end",
				"res");

			if (string.IsNullOrEmpty(result))
				return false;

			return result.IndexOf("Fishing Pole", StringComparison.OrdinalIgnoreCase) >= 0
				|| result.IndexOf("Удо", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		private void EquipFishingPole()
		{
			Console.WriteLine("[Fishing] Equipping fishing pole...");
			me.ExecLua(@"
				for bag = 0, 4 do
					for slot = 1, GetContainerNumSlots(bag) do
						local itemLink = GetContainerItemLink(bag, slot)
						if itemLink and (string.find(itemLink, 'Fishing Pole')
							or string.find(itemLink, 'Удочка')
							or string.find(itemLink, 'Удо'))
						then
							PickupContainerItem(bag, slot)
							UseInventoryItem(16)
							return
						end
					end
				end
			");
		}

		private bool SpellInSpellbook(int spellId)
		{
			string result = me.ExecLuaAndGetResult(
				$"res = tostring(IsSpellKnown({spellId}))", "res");
			return result == "true" || result == "1";
		}

		public override void Dispose()
		{
			_bitePollerRunning = false;
			if (_bitePollerThread != null && _bitePollerThread.IsAlive)
			{
				_bitePollerThread.Join(1000);
			}

			Console.WriteLine($"[Fishing v5.0] Disposed. Stats: {lootCounter} loots, {biteCounter} bites, {consecutiveFails} fails.");
		}
	}
}