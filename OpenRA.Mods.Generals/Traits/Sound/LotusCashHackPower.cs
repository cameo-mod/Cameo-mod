#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public enum LotusHackPhase { Unpack, Prepare, Trigger, Pack, Done }

	public enum LotusHackEvent { None, Unpacked, Prepared, Triggered, Aborted, Finished }

	/// <summary>
	/// The Black Lotus's steal cash timeline, one tick at a time and with no engine type in it (Zero Hour SpecialAbilityUpdate.cpp: reach range, unpack, prepare, trigger, pack).
	/// The target must be alive and detectable while the Lotus unpacks and prepares; after that only its life counts. A lost target sends the Lotus to pack with nothing stolen.
	/// </summary>
	public sealed class LotusHackClock
	{
		readonly int unpack;
		readonly int prepare;
		readonly int pack;
		int left;

		public LotusHackPhase Phase { get; private set; }
		public bool Cancelled { get; private set; }

		public LotusHackClock(int unpackTicks, int prepareTicks, int packTicks)
		{
			unpack = Math.Max(1, unpackTicks);
			prepare = Math.Max(1, prepareTicks);
			pack = Math.Max(1, packTicks);
			Phase = LotusHackPhase.Unpack;
			left = unpack;
		}

		/// <summary>Ends the hack early. The Lotus still packs, as retail's does.</summary>
		void Cancel()
		{
			Cancelled = true;
			Phase = LotusHackPhase.Pack;
			left = pack;
		}

		public LotusHackEvent Tick(bool targetAlive, bool targetDetectable)
		{
			switch (Phase)
			{
				case LotusHackPhase.Unpack:
				case LotusHackPhase.Prepare:
					if (!targetAlive || !targetDetectable)
					{
						Cancel();
						return LotusHackEvent.Aborted;
					}

					if (--left > 0)
						return LotusHackEvent.None;

					if (Phase == LotusHackPhase.Unpack)
					{
						Phase = LotusHackPhase.Prepare;
						left = prepare;
						return LotusHackEvent.Unpacked;
					}

					Phase = LotusHackPhase.Trigger;
					return LotusHackEvent.Prepared;

				case LotusHackPhase.Trigger:
					if (!targetAlive)
					{
						Cancel();
						return LotusHackEvent.Aborted;
					}

					Phase = LotusHackPhase.Pack;
					left = pack;
					return LotusHackEvent.Triggered;

				case LotusHackPhase.Pack:
					if (--left > 0)
						return LotusHackEvent.None;

					Phase = LotusHackPhase.Done;
					return LotusHackEvent.Finished;

				default:
					return LotusHackEvent.None;
			}
		}

		/// <summary>The player moved or stopped the Lotus before the hack landed. True when the order was still cancellable.</summary>
		public bool CanInterrupt => Phase == LotusHackPhase.Unpack || Phase == LotusHackPhase.Prepare;
	}

	public static class LotusCashHackRules
	{
		/// <summary>Retail takes the smaller of the set amount and what the victim's player holds (SpecialAbilityUpdate.cpp 1478 to 1526).</summary>
		public static int Stolen(int amount, int targetFunds)
		{
			return Math.Max(0, Math.Min(amount, targetFunds));
		}

		/// <summary>A target is valid while it is alive, in the world, an enemy of the right kind and not under construction (the yaml drops the target type then).</summary>
		public static bool Valid(bool alive, bool inWorld, bool relationshipOk, bool hasTargetType)
		{
			return alive && inWorld && relationshipOk && hasTargetType;
		}
	}

	[Desc("Black Lotus's Steal Cash (Zero Hour SpecialAbilityBlackLotusStealCashHack). The Lotus walks into range of an enemy supply building, unpacks, hacks, and takes up to Amount credits from its owner.")]
	public class LotusCashHackPowerInfo : SupportPowerInfo
	{
		[Desc("Most credits taken. Less is taken when the victim holds less.")]
		public readonly int Amount = 1000;

		[Desc("How near the Lotus must be to the target before it starts (retail StartAbilityRange 150, scaled).")]
		public readonly WDist Range = new WDist(6144);

		[Desc("Ticks to unpack, to prepare and to pack (retail UnpackTime 6730, PreparationTime 6000, PackTime 5800 ms at 30 ticks a second).")]
		public readonly int UnpackTicks = 202;
		[Desc("Ticks of preparing after unpacking, before the cash is taken.")]
		public readonly int PrepareTicks = 180;
		[Desc("Ticks of packing up after the cash is taken.")]
		public readonly int PackTicks = 174;

		[Desc("Experience points the Lotus gains when the hack lands (retail AwardXPForTriggering 20, doubled in this pack's scale).")]
		public readonly int Experience = 40;

		[Desc("Actors with one of these target types can be hacked. The yaml tool adds the type to the supply buildings.")]
		public readonly BitSet<TargetableType> TargetTypes = new BitSet<TargetableType>("LotusCashHack");

		[Desc("Only take from players in these relationships to the Lotus.")]
		public readonly PlayerRelationship ValidRelationships = PlayerRelationship.Enemy;

		[Desc("Condition the Lotus has from the moment it starts hacking until it has packed (a hook for the hacking art).")]
		[GrantedConditionReference]
		public readonly string HackingCondition = "lotus-cash-hacking";

		[Desc("Voice phrases of the Lotus's voice set: when the button is picked, when the hack starts and when the cash lands.")]
		[VoiceReference]
		public readonly string ModeVoice = null;

		[VoiceReference]
		[Desc("Voice phrase played when the hack starts.")]
		public readonly string OrderVoice = null;

		[VoiceReference]
		[Desc("Voice phrase played when the cash is taken.")]
		public readonly string CompleteVoice = null;

		[Desc("Sound played at the target when the cash is taken.")]
		public readonly string OnFireSound = null;

		[NotificationReference("Speech")]
		[Desc("Speech notification the victim hears.")]
		public readonly string VictimNotification = null;

		[Desc("Text line the victim sees.")]
		public readonly string VictimTextNotification = null;

		[Desc("Show the amount floating over the target.")]
		public readonly bool ShowTicks = true;

		public override object Create(ActorInitializer init) { return new LotusCashHackPower(init.Self, this); }
	}

	/// <summary>The power's charge. It is held full-cost while the Lotus hacks and starts its reload when the hack ends; a hack that never lands gives the charge back.</summary>
	public class LotusCashHackInstance : SupportPowerInstance
	{
		readonly LotusCashHackPower power;

		public LotusCashHackInstance(string key, SupportPowerInfo info, SupportPowerManager manager, LotusCashHackPower power)
			: base(key, info, manager)
		{
			this.power = power;
		}

		public override void Tick()
		{
			base.Tick();
			if (power.Busy)
				remainingSubTicks = TotalTicks * 100;
		}

		public override void Activate(Order order)
		{
			if (power.Busy)
				return;

			base.Activate(order);
		}

		public void Refund() { remainingSubTicks = 0; }
	}

	public class LotusCashHackPower : SupportPower
	{
		public readonly LotusCashHackPowerInfo info;
		public bool Busy;
		LotusCashHackInstance instance;

		public LotusCashHackPower(Actor self, LotusCashHackPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override SupportPowerInstance CreateInstance(string key, SupportPowerManager manager)
		{
			instance = new LotusCashHackInstance(key, info, manager, this);
			return instance;
		}

		public static void Say(Actor self, string phrase)
		{
			// the hack runs on every machine; retail plays her lines for the owner only
			if (phrase == null || !GeneralsOwnerVoice.Hears(self.Owner, self.World.LocalPlayer))
				return;

			foreach (var v in self.TraitsImplementing<IVoiced>())
				if (v.PlayVoice(self, phrase, self.Owner.Faction.InternalName))
					return;
		}

		public bool CanHack(Actor target)
		{
			if (target == null)
				return false;

			return LotusCashHackRules.Valid(!target.IsDead, target.IsInWorld,
				info.ValidRelationships.HasRelationship(Self.Owner.RelationshipWith(target.Owner)),
				target.GetEnabledTargetTypes().Overlaps(info.TargetTypes));
		}

		public void Refund() { instance?.Refund(); }

		public void Finished() { instance?.ResetTimer(); }

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			Say(self, info.ModeVoice);
			self.World.OrderGenerator = new SelectLotusCashTarget(self.World, order, manager, this);
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			var target = order.Target.Type == TargetType.Actor ? order.Target.Actor : null;
			if (Busy || !CanHack(target) || self.IsDead || !self.IsInWorld)
			{
				Refund();
				return;
			}

			base.Activate(self, order, manager);
			Busy = true;
			self.QueueActivity(false, new LotusCashHack(self, this, target));
		}

		sealed class SelectLotusCashTarget : OrderGenerator
		{
			protected override MouseActionType ActionType => MouseActionType.SupportPower;
			readonly string order;
			readonly SupportPowerManager manager;
			readonly LotusCashHackPower power;

			public SelectLotusCashTarget(World world, string order, SupportPowerManager manager, LotusCashHackPower power)
				: base(world)
			{
				this.order = order;
				this.manager = manager;
				this.power = power;
			}

			Actor UnderCursor(World world, MouseInput mi)
			{
				return world.ScreenMap.ActorsAtMouse(mi).Select(a => a.Actor)
					.FirstOrDefault(a => power.CanHack(a) && !world.FogObscures(a));
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				var a = UnderCursor(world, mi);
				if (a == null)
					yield break;

				world.CancelInputMode();
				yield return new Order(order, manager.Self, Target.FromActor(a), false) { SuppressVisualFeedback = true };
			}

			protected override void Tick(World world)
			{
				if (!manager.Powers.TryGetValue(order, out var p) || !p.Active || !p.Ready)
					world.CancelInputMode();
			}

			protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }
			protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world) { yield break; }

			protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				return UnderCursor(world, mi) != null ? power.info.Cursor : power.info.BlockedCursor;
			}
		}
	}

	/// <summary>The hack itself: go into range, then play LotusHackClock on the target, and take the cash when it triggers.</summary>
	public class LotusCashHack : Activity
	{
		readonly LotusCashHackPower power;
		readonly LotusCashHackPowerInfo info;
		readonly Actor target;
		readonly IMove move;
		LotusHackClock clock;
		int token = Actor.InvalidConditionToken;
		int approaches;
		bool landed;

		public LotusCashHack(Actor self, LotusCashHackPower power, Actor target)
		{
			this.power = power;
			info = power.info;
			this.target = target;
			move = self.TraitOrDefault<IMove>();
			IsInterruptible = true;
			ActivityType = ActivityType.Ability;
		}

		bool Detectable(Actor self) => target.IsInWorld && target.IsTargetableBy(self);

		public override bool Tick(Actor self)
		{
			if (clock == null)
			{
				if (IsCanceling || !power.CanHack(target))
					return true;

				if (!Target.FromActor(target).IsInRange(self.CenterPosition, info.Range))
				{
					if (move == null || approaches++ >= 6)
						return true;

					QueueChild(move.MoveWithinRange(Target.FromActor(target), info.Range, target.CenterPosition, Color.Red));
					return false;
				}

				clock = new LotusHackClock(info.UnpackTicks, info.PrepareTicks, info.PackTicks);
				if (!string.IsNullOrEmpty(info.HackingCondition))
					token = self.GrantCondition(info.HackingCondition);

				LotusCashHackPower.Say(self, info.OrderVoice);
			}

			if (IsCanceling && clock.CanInterrupt)
				return true;

			var alive = power.CanHack(target);
			switch (clock.Tick(alive, alive && Detectable(self)))
			{
				case LotusHackEvent.Aborted:
				case LotusHackEvent.Prepared:
					IsInterruptible = false;
					break;
				case LotusHackEvent.Triggered:
					Land(self);
					break;
				case LotusHackEvent.Finished:
					if (landed)
						power.Finished();
					return true;
			}

			return false;
		}

		void Land(Actor self)
		{
			landed = true;
			var theirs = target.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
			var mine = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
			var stolen = 0;
			if (theirs != null && mine != null)
			{
				stolen = LotusCashHackRules.Stolen(info.Amount, theirs.Cash + theirs.Resources);
				if (stolen > 0)
				{
					theirs.TakeCash(stolen);
					mine.GiveCash(stolen);
				}
			}

			self.TraitOrDefault<GainsExperience>()?.GiveExperience(info.Experience);

			if (info.OnFireSound != null)
				Game.Sound.Play(SoundType.World, info.OnFireSound, target.CenterPosition);

			if (info.VictimNotification != null)
				Game.Sound.PlayNotification(self.World.Map.Rules, target.Owner, "Speech", info.VictimNotification, target.Owner.Faction.InternalName);

			TextNotificationsManager.AddTransientLine(target.Owner, info.VictimTextNotification);

			if (info.ShowTicks && stolen > 0)
			{
				var pos = target.CenterPosition;
				var color = self.OwnerColor();
				self.World.AddFrameEndTask(w => w.Add(new FloatingText(pos, color, FloatingText.FormatCashTick(stolen), 30)));
			}

			LotusCashHackPower.Say(self, info.CompleteVoice);
		}

		protected override void OnLastRun(Actor self)
		{
			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);

			power.Busy = false;
			if (!landed)
				power.Refund();
		}

		protected override void OnActorDispose(Actor self)
		{
			power.Busy = false;
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (target != null && target.IsInWorld)
				yield return new TargetLineNode(Target.FromActor(target), Color.Red);
		}
	}
}
