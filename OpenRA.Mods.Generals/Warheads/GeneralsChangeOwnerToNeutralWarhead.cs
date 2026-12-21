#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project). Copy of an upstream Cameo warhead with the Invalid-target guard
 * (G10 hold B, lead 2026-12-01 08:23, ruling (1)(b)): the Generals weapons use this copy; upstream's file goes back to the base text.
 */
#endregion

using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Warheads
{
	[Desc("Changes targets to neutral.")]
	public class GeneralsChangeOwnerToNeutralWarhead : Warhead
	{
		[Desc("Faction to change to.")]
		public readonly string Owner = "Neutral";

		public readonly WDist Range = WDist.FromCells(1);

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			// A projectile can outlive its target: the actor dies, or is otherwise
			// gone, between firing and impact, and the Target degrades to Invalid.
			// `Target.CenterPosition` THROWS for an Invalid target (Target.cs:169),
			// so the non-Actor branch below took the whole match down with
			// "Attempting to query the position of an invalid Target".
			// Every equivalent warhead in OpenRA.Mods.Common opens with this guard;
			// see CreateEffectWarhead.cs:115, FireClusterWarhead.cs:49,
			// LeaveSmudgeWarhead.cs:36, DestroyResourceWarhead.cs:34.
			if (target.Type == TargetType.Invalid)
				return;

			var firedBy = args.SourceActor;
			var actors = target.Type == TargetType.Actor ? new[] { target.Actor } :
				firedBy.World.FindActorsInCircle(target.CenterPosition, Range);

			foreach (var a in actors)
			{
				// Don't do anything on friendly fire
				if (a.Owner == firedBy.Owner)
					continue;

				if (!target.IsValidFor(firedBy))
					return;

				if (!IsValidAgainst(a, firedBy))
					continue;

				a.ChangeOwner(a.World.Players.First(p => p.InternalName == Owner)); // Permanent

				// Stop shooting, you have new enemies
				a.CancelActivity();
			}
		}
	}
}
