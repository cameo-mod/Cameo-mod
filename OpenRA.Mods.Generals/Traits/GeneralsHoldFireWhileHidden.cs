#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Stock Zero Hour: an idle unit that is stealthed picks no target on its own unless its AutoAcquireEnemiesWhenIdle has STEALTHED",
		"(AIUpdate.cpp 4483-4488 and 4525-4540), so it does not give itself away. Attack orders, attack-move and guard are not affected.",
		"A unit that is hit fires back only when the attacker can see it (ActiveBody.cpp 780-783: stealthed units retaliate only when detected).")]
	public class GeneralsHoldFireWhileHiddenInfo : ConditionalTraitInfo, Requires<AutoTargetInfo>
	{
		[Desc("Ticks after being hit, while detected, during which the unit picks targets as usual. 0 for drones, which never retaliate (ActiveBody.cpp 750-753).")]
		public readonly int ProvokedTicks = 75;

		public override object Create(ActorInitializer init) { return new GeneralsHoldFireWhileHidden(this); }
	}

	public class GeneralsHoldFireWhileHidden : ConditionalTrait<GeneralsHoldFireWhileHiddenInfo>, IOverrideAutoTarget, INotifyDamage, ITick, ISync
	{
		Cloak[] cloaks;
		[VerifySync]
		int provoked;

		public GeneralsHoldFireWhileHidden(GeneralsHoldFireWhileHiddenInfo info)
			: base(info) { }

		protected override void Created(Actor self)
		{
			cloaks = self.TraitsImplementing<Cloak>().ToArray();
			base.Created(self);
		}

		public static bool HoldsFire(bool traitDisabled, bool idle, bool hidden, int provokedTicks)
		{
			return !traitDisabled && idle && hidden && provokedTicks <= 0;
		}

		// An override that hands back no target: the idle scan finds nothing. A unit with an order or an activity is not idle and scans as usual.
		// An aircraft with nothing to do hovers in FlyIdle, an activity that runs the idle scan itself, so that counts as idle too.
		bool IOverrideAutoTarget.TryGetAutoTargetOverride(Actor self, out Target target)
		{
			target = Target.Invalid;
			return HoldsFire(IsTraitDisabled, self.IsIdle || self.CurrentActivity is FlyIdle, cloaks.Any(c => c.Cloaked), provoked);
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value > 0 && e.Attacker != null && !e.Attacker.Disposed && !e.Attacker.AppearsFriendlyTo(self)
				&& cloaks.All(c => c.IsVisible(self, e.Attacker.Owner)))
				provoked = Info.ProvokedTicks;
		}

		void ITick.Tick(Actor self)
		{
			if (provoked > 0)
				provoked--;
		}
	}
}
