#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules (2026-12-01; Microwave weapon choice and Stryker proofs). Each shot an armament fires writes one debug.log",
		"line: tick, the actor, its armament name and weapon, the target (actor name and id, or the cell) and the distance in world units. A weapon that deals",
		"no damage leaves no DamageDebug line, so this is how a test shows it fired.")]
	public class LogsAttacksInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new LogsAttacks(); }
	}

	public class LogsAttacks : INotifyAttack
	{
		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			var what = target.Type == TargetType.Actor ? target.Actor.Info.Name + " id " + target.Actor.ActorID
				: target.Type == TargetType.FrozenActor ? "frozen " + target.FrozenActor.Info.Name
				: target.Type == TargetType.Invalid ? "invalid id 0"
				: "cell " + self.World.Map.CellContaining(target.CenterPosition);
			// 2026-12-03: a burst whose target died reaches here with an Invalid target; CenterPosition on it throws and ended the squad film at tick 130.
			var dist = target.Type == TargetType.Invalid ? -1 : (target.CenterPosition - self.CenterPosition).HorizontalLength;
			Log.Write("debug", "LogsAttacks: tick " + self.World.WorldTick + " " + self.Info.Name + " id " + self.ActorID + " " + a.Info.Name + " weapon "
				+ a.Info.Weapon + " at " + what + " dist " + dist);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }
	}
}
