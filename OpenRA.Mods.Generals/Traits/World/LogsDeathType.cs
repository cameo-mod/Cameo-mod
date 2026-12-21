#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Linq;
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
	[Desc("Used only by a test map's rules (tools/make-death-type-proof-map.py, 2026-11-26). When the actor dies, writes to debug.log its name, id, tick, the killer, ",
		"the damage types of the killing blow and the order of its INotifyCrushed traits (Crushable before WithDeathAnimation means Killed runs before the crush ",
		"flag is set, so a crush kill with an empty damage set plays WithDeathAnimation's FallbackSequence).")]
	public class LogsDeathTypeInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new LogsDeathType(); }
	}

	public class LogsDeathType : INotifyKilled
	{
		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			var killer = e.Attacker != null && !e.Attacker.Disposed ? e.Attacker.Info.Name + " id " + e.Attacker.ActorID : "none";
			var crushOrder = string.Join(">", self.TraitsImplementing<INotifyCrushed>().Select(t => t.GetType().Name));
			Log.Write("debug", "LogsDeathType: tick " + self.World.WorldTick + " " + self.Info.Name + " id " + self.ActorID + " killed by " + killer
				+ " damage " + e.Damage.Value + " types " + e.Damage.DamageTypes + " crushorder " + crushOrder);
		}
	}
}
