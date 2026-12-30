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

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour, the Stealth General's Supply Stash (StealthGeneral.ini, SupplyCenterProductionExitUpdate and SupplyCenterDockUpdate):
	//   GrantTemporaryStealth = 20000 ; a worker the Stash makes, and a worker dropping cash there, is hidden for 20 s. "Loses it when player order given."
	// Both updates grant it only while the Stash itself is hidden (SupplyCenterDockUpdate.cpp and SupplyCenterProductionExitUpdate.cpp test
	// OBJECT_STATUS_STEALTHED on the Stash), which takes Camo Netting and a Stash that has not just been hit.

	/// <summary>The count of the temporary stealth: started by a hidden Stash, ended by time or by an order.</summary>
	public sealed class TemporaryStealthTimer
	{
		public int Left { get; private set; }

		public bool Active => Left > 0;

		/// <summary>True when a hidden building is left with less aboard than was brought to it, which is a cash drop there.</summary>
		public static bool Earned(bool hostHidden, int aboardAtDock, int aboardNow)
		{
			return hostHidden && aboardNow < aboardAtDock;
		}

		public void Start(int ticks)
		{
			Left = ticks;
		}

		public void Cancel()
		{
			Left = 0;
		}

		public void Tick()
		{
			if (Left > 0)
				Left--;
		}
	}

	[Desc("Grants a condition for a while when a hidden building with GeneralsTemporaryStealthSource makes the actor or takes its cargo; any order to the actor ends it.")]
	public class GeneralsTemporaryStealthInfo : ConditionalTraitInfo
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("The condition granted while the time runs.")]
		public readonly string Condition = null;

		[Desc("Ticks the condition lasts (retail 20000 ms, 30 ticks a retail second).")]
		public readonly int Duration = 600;

		public override object Create(ActorInitializer init) { return new GeneralsTemporaryStealth(this); }
	}

	public sealed class GeneralsTemporaryStealth : ConditionalTrait<GeneralsTemporaryStealthInfo>, ITick, INotifyDockClient, IResolveOrder, ISync
	{
		readonly TemporaryStealthTimer timer = new();
		int token = Actor.InvalidConditionToken;

		[VerifySync]
		bool made;

		[VerifySync]
		int aboardAtDock;

		[VerifySync]
		int Left => timer.Left;

		public GeneralsTemporaryStealth(GeneralsTemporaryStealthInfo info)
			: base(info) { }

		/// <summary>Told by a hidden building that it has just made this actor. The time starts on the actor's first tick, when its own conditions are in.</summary>
		public void MadeByHiddenBuilding()
		{
			made = true;
		}

		/// <summary>True while any of the actor's cloaks has it hidden.</summary>
		public static bool Hidden(Actor actor)
		{
			return actor.TraitsImplementing<Cloak>().Any(c => c.Cloaked);
		}

		void ITick.Tick(Actor self)
		{
			if (made)
			{
				made = false;
				if (!IsTraitDisabled)
					timer.Start(Info.Duration);
			}

			timer.Tick();
			Apply(self);
		}

		void Apply(Actor self)
		{
			var on = timer.Active && !IsTraitDisabled;
			if (on && token == Actor.InvalidConditionToken)
				token = self.GrantCondition(Info.Condition);
			else if (!on && token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}

		static int Aboard(Actor self)
		{
			return self.TraitsImplementing<IStoresResources>().Sum(s => s.ContentsSum);
		}

		void INotifyDockClient.Docked(Actor self, Actor host)
		{
			aboardAtDock = Aboard(self);
		}

		void INotifyDockClient.Undocked(Actor self, Actor host)
		{
			// The original starts the time on the cash drop: a docking broken off with nothing paid in starts nothing.
			if (IsTraitDisabled || host.Disposed || !host.Info.HasTraitInfo<GeneralsTemporaryStealthSourceInfo>()
				|| !host.TraitsImplementing<IAcceptResources>().Any() || !TemporaryStealthTimer.Earned(Hidden(host), aboardAtDock, Aboard(self)))
				return;

			timer.Start(Info.Duration);
			Apply(self);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			made = false;
			timer.Cancel();
			Apply(self);
		}
	}

	[Desc("A building that hides the workers it makes, and those that drop cash there, while it is itself hidden.")]
	public class GeneralsTemporaryStealthSourceInfo : TraitInfo<GeneralsTemporaryStealthSource> { }

	public sealed class GeneralsTemporaryStealthSource : INotifyProduction
	{
		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			if (GeneralsTemporaryStealth.Hidden(self))
				other.TraitOrDefault<GeneralsTemporaryStealth>()?.MadeByHiddenBuilding();
		}
	}
}
