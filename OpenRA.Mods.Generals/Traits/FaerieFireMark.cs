using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Marks the actor as painted by an Avenger target designator (ZH FAERIE_FIRE status).",
		"The mark expires on its own after the paint duration.")]
	public class FaerieFireMarkInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new FaerieFireMark(); }
	}

	public class FaerieFireMark
	{
		int expiresAt;

		public void Paint(int until)
		{
			if (until > expiresAt)
				expiresAt = until;
		}

		public bool IsPainted(World world)
		{
			return world.WorldTick < expiresAt;
		}
	}
}
