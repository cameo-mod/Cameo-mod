#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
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
	[Desc("Used only by a test map's rules (A1 scripted proofs). Every LogEvery ticks, and at every change of health, writes to debug.log the health of each actor of the player Player whose type is in Types:",
		"'ScriptedHealth: tick T type id N at X,Y hp H of M'. A test reads the damage one weapon did to one target from the drop in health. It does nothing in any other map.")]
	public class ScriptedHealthLogInfo : TraitInfo
	{
		[FieldLoader.Require]
		public readonly string Player = null;

		[FieldLoader.Require]
		public readonly string[] Types = Array.Empty<string>();

		[Desc("Also log every this many ticks even when health did not change (0: only changes).")]
		public readonly int LogEvery = 0;

		[Desc("Weapon names (any case) whose loaded warheads are written to debug.log once at the first tick: type, Damage, Versus, and for spread damage the Spread, Falloff and Range as the game parsed them.")]
		public readonly string[] DumpWeapons = Array.Empty<string>();

		public override object Create(ActorInitializer init) { return new ScriptedHealthLog(this); }
	}

	public class ScriptedHealthLog : ITick
	{
		readonly ScriptedHealthLogInfo info;
		readonly System.Collections.Generic.Dictionary<uint, int> last = new System.Collections.Generic.Dictionary<uint, int>();

		public ScriptedHealthLog(ScriptedHealthLogInfo info)
		{
			this.info = info;
			GeneralsHealth.DebugDamage = true;
		}

		bool dumped;

		void Dump(World world)
		{
			foreach (var name in info.DumpWeapons)
			{
				if (!world.Map.Rules.Weapons.TryGetValue(name.ToLowerInvariant(), out var w))
				{
					Log.Write("debug", "WeaponDump: " + name + " not found");
					continue;
				}

				foreach (var wh in w.Warheads)
				{
					var line = "WeaponDump: " + name + " range " + w.Range + " " + wh.GetType().Name;
					foreach (var f in wh.GetType().GetFields().Where(f => f.Name is "Damage" or "Spread" or "Falloff" or "Range" or "Versus"))
					{
						var v = f.GetValue(wh);
						try
						{
							line += " " + f.Name + "=" + (v is System.Collections.IEnumerable e && !(v is string) ? string.Join(",", e.Cast<object>()) : v);
						}
						catch (InvalidOperationException)
						{
							line += " " + f.Name + "=unset";
						}
					}

					Log.Write("debug", line);
				}
			}
		}

		void ITick.Tick(Actor self)
		{
			if (!dumped)
			{
				dumped = true;
				Dump(self.World);
			}

			var tick = self.World.WorldTick;
			foreach (var a in self.World.Actors.Where(a => a.IsInWorld && a.Owner.InternalName == info.Player && info.Types.Contains(a.Info.Name)))
			{
				var health = a.TraitOrDefault<IHealth>();
				if (health == null)
					continue;

				var hp = a.IsDead ? 0 : health.HP;
				var changed = !last.TryGetValue(a.ActorID, out var before) || before != hp;
				if (changed || (info.LogEvery > 0 && tick % info.LogEvery == 0))
					Log.Write("debug", "ScriptedHealth: tick " + tick + " " + a.Info.Name + " id " + a.ActorID + " at " + a.Location + " hp " + hp + " of " + health.MaxHP);

				last[a.ActorID] = hp;
			}
		}
	}
}
