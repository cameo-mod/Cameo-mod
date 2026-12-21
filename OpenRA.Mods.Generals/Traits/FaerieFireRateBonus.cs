using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Shots at a target marked by an Avenger designator reload faster (ZH TARGET_FAERIE_FIRE RATE_OF_FIRE 150%).")]
	public class FaerieFireRateBonusInfo : TraitInfo
	{
		[Desc("Reload delay as a percentage while the target is marked. 67 is a 150% rate of fire.")]
		public readonly int Modifier = 67;

		public override object Create(ActorInitializer init) { return new FaerieFireRateBonus(this); }
	}

	public class FaerieFireRateBonus : IReloadModifier, INotifyAttack
	{
		readonly FaerieFireRateBonusInfo info;
		bool targetMarked;

		public FaerieFireRateBonus(FaerieFireRateBonusInfo info)
		{
			this.info = info;
		}

		int IReloadModifier.GetReloadModifier(string armamentName)
		{
			return targetMarked ? info.Modifier : 100;
		}

		// Runs before each shot, and before the reload delay for that shot is calculated.
		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel)
		{
			var mark = target.Type == TargetType.Actor ? target.Actor.TraitOrDefault<FaerieFireMark>() : null;
			targetMarked = mark != null && mark.IsPainted(self.World);
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel) { }
	}
}
