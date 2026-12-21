#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Linq;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules. After Delay ticks every actor of the player Attacker whose type is in Attackers is ordered to attack the nearest actor of the player Victim (the order a right click sends),",
		"and again every Repeat ticks. It does nothing in any other map.")]
	public class ScriptedAttackInfo : TraitInfo
	{
		[Desc("Internal name of the attacking player.")]
		public readonly string Attacker = "Human";

		[Desc("Internal name of the player attacked.")]
		public readonly string Victim = "Target";

		[Desc("Actor type names that attack.")]
		public readonly string[] Attackers = Array.Empty<string>();

		[Desc("The order sent (Attack, or EnterTransport to make infantry enter a building that holds cargo).")]
		public readonly string OrderName = "Attack";

		[Desc("If not empty, only actors of these types are chosen as the target.")]
		public readonly string[] VictimTypes = Array.Empty<string>();

		[Desc("False: a victim need not have health (a crate): the order's target is then the victim's cell, since a crate is not targetable.")]
		public readonly bool VictimNeedsHealth = true;

		[Desc("Ticks after the world loads before the first order.")]
		public readonly int Delay = 30;

		[Desc("Repeat the orders every this many ticks (0 = once).")]
		public readonly int Repeat = 90;

		public override object Create(ActorInitializer init) { return new ScriptedAttack(this); }
	}

	public class ScriptedAttack : ITick
	{
		readonly ScriptedAttackInfo info;
		int ticks;

		public ScriptedAttack(ScriptedAttackInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			if (ticks < info.Delay || (ticks - info.Delay) % (info.Repeat > 0 ? info.Repeat : int.MaxValue) != 0)
				return;

			var world = self.World;
			var victims = world.Actors.Where(a => !a.IsDead && a.Owner.InternalName == info.Victim && (!info.VictimNeedsHealth || a.Info.HasTraitInfo<IHealthInfo>()) && (info.VictimTypes.Length == 0 || info.VictimTypes.Contains(a.Info.Name))).ToList();
			foreach (var attacker in world.Actors.Where(a => !a.IsDead && a.Owner.InternalName == info.Attacker && info.Attackers.Contains(a.Info.Name)))
			{
				var victim = victims.OrderBy(v => (v.CenterPosition - attacker.CenterPosition).HorizontalLengthSquared).FirstOrDefault();
				if (victim == null)
					continue;

				Log.Write("debug", "ScriptedAttack: tick " + ticks + " " + attacker.Info.Name + " " + info.OrderName + " " + victim.Info.Name + " " + victim.ActorID);
				world.IssueOrder(new Order(info.OrderName, attacker, (info.VictimNeedsHealth ? Target.FromActor(victim) : Target.FromCell(world, victim.Location)), false));
			}
		}
	}
}
