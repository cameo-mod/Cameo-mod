#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Grants its condition once, when the actor arrives at a target its owner ordered it to attack (an attack order, or a forced one, on a unit,",
		"a building or the ground). Attacks the actor starts by itself, attack-move, guard and hitting back never count.")]
	public sealed class GeneralsDirectAttackInfo : ConditionalTraitInfo, Requires<AttackFrontalInfo>
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("Condition granted on arrival. It stays.")]
		public readonly string Condition = null;

		public override object Create(ActorInitializer init) { return new GeneralsDirectAttack(init.Self, this); }
	}

	/// <summary>Says once that an ordered attack has arrived.</summary>
	public sealed class GeneralsDirectArrival
	{
		bool arrived;

		/// <param name="attacking">The current activity is an attack.</param>
		/// <param name="canceled">That activity has been told to stop: another order replaced it.</param>
		/// <param name="ordered">The attack was ordered: the engine draws a target line for those, and none for attacks a unit starts itself.</param>
		/// <param name="aiming">The target is in range.</param>
		public bool Step(bool attacking, bool canceled, bool ordered, bool aiming)
		{
			if (arrived || !attacking || canceled || !ordered || !aiming)
				return false;

			arrived = true;
			return true;
		}
	}

	// Reads only the unit's own activity and attack state, which every player's computer has alike.
	public sealed class GeneralsDirectAttack : ConditionalTrait<GeneralsDirectAttackInfo>, ITick
	{
		readonly GeneralsDirectArrival arrival = new();
		readonly AttackFrontal[] attacks;

		public GeneralsDirectAttack(Actor self, GeneralsDirectAttackInfo info)
			: base(info)
		{
			attacks = self.TraitsImplementing<AttackFrontal>().ToArray();
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || self.CurrentActivity is not Attack attack)
				return;

			if (arrival.Step(true, attack.IsCanceling, attack.TargetLineNodes(self).Any(), attacks.Any(a => !a.IsTraitDisabled && a.IsAiming)))
				self.GrantCondition(Info.Condition);
		}
	}
}
