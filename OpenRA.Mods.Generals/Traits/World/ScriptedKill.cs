#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Linq;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules (A44, the airfield door-closing film). At tick Tick the first actor of the player Player whose type is in Types and that stands on the ground",
		"(altitude 0) is killed, once. It does nothing in any other map.")]
	public class ScriptedKillInfo : TraitInfo
	{
		[FieldLoader.Require]
		public readonly string Player = null;

		[FieldLoader.Require]
		public readonly string[] Types = System.Array.Empty<string>();

		[Desc("World tick of the kill. It waits (up to every tick afterwards) until a matching actor stands on the ground.")]
		public readonly int Tick = 600;

		[Desc("Damage types of the killing blow (2026-12-01, death damage step B2: a FireWarheadsOnDeath DeathTypes filter is tested by killing with a listed",
			"type and with an unlisted one). Empty: a kill with no type, as before.")]
		public readonly BitSet<DamageType> DamageTypes = default;

		public override object Create(ActorInitializer init) { return new ScriptedKill(this); }
	}

	public class ScriptedKill : ITick
	{
		readonly ScriptedKillInfo info;
		bool done;

		public ScriptedKill(ScriptedKillInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			if (done || self.World.WorldTick < info.Tick)
				return;

			var victim = self.World.Actors.FirstOrDefault(a => !a.IsDead && a.IsInWorld && a.Owner.InternalName == info.Player && info.Types.Contains(a.Info.Name)
				&& self.World.Map.DistanceAboveTerrain(a.CenterPosition).Length == 0);
			if (victim == null)
				return;

			done = true;
			Log.Write("debug", "ScriptedKill: tick " + self.World.WorldTick + " " + victim.Info.Name + " " + victim.ActorID + " killed on the ground, types " + string.Join(",", info.DamageTypes));
			victim.Kill(victim, info.DamageTypes);
		}
	}
}
