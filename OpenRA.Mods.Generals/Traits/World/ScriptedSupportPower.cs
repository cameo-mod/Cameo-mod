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
	[Desc("Used only by a test map's rules. After Delay ticks it fires the named support power of the named player at TargetCell (the same order a click on the",
		"power would send), then writes to debug.log every LogEvery ticks where each actor named in Watch is and what health it has, so a replay-free test can",
		"read what the power did. After RunTicks ticks it quits the game. It does nothing in any other map.")]
	public class ScriptedSupportPowerInfo : TraitInfo
	{
		[Desc("Internal name of the player whose power is fired.")]
		public readonly string Player = "Human";

		[Desc("The support power's order key (its OrderName).")]
		public readonly string Power = "";

		[Desc("Ticks after the world loads before the power is fired.")]
		public readonly int Delay = 150;

		[Desc("The cell the power is aimed at.")]
		public readonly CPos TargetCell = CPos.Zero;

		[Desc("Write a log line every this many ticks.")]
		public readonly int LogEvery = 15;

		[Desc("Quit after this many ticks.")]
		public readonly int RunTicks = 1200;

		[Desc("Actor type names to report (position, distance to the target, health).")]
		public readonly string[] Watch = Array.Empty<string>();

		public override object Create(ActorInitializer init) { return new ScriptedSupportPower(this); }
	}

	public class ScriptedSupportPower : ITick
	{
		readonly ScriptedSupportPowerInfo info;
		int ticks;
		bool fired;

		public ScriptedSupportPower(ScriptedSupportPowerInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			var world = self.World;

			if (!fired && ticks >= info.Delay)
			{
				fired = true;
				var player = world.Players.FirstOrDefault(p => p.InternalName == info.Player);
				var manager = player?.PlayerActor.TraitOrDefault<SupportPowerManager>();
				// AllowMultiple powers are keyed OrderName_ActorID (SupportPowerManager.cs 51): tools/stage-scripted-power-prefix.py, 2026-11-26
				var powerKey = manager != null && !manager.Powers.ContainsKey(info.Power)
					? manager.Powers.Keys.FirstOrDefault(k => k.StartsWith(info.Power + "_", StringComparison.Ordinal)) ?? info.Power : info.Power;
				if (manager == null)
				{
					Log.Write("debug", "ScriptedSupportPower: no player or no SupportPowerManager for " + info.Player);
				}
				else if (!manager.Powers.TryGetValue(powerKey, out var instance))
				{
					Log.Write("debug", "ScriptedSupportPower: power " + info.Power + " not found; the player has: " + string.Join(", ", manager.Powers.Keys));
				}
				else
				{
					Log.Write("debug", "ScriptedSupportPower: tick " + ticks + " power " + powerKey + " ready=" + instance.Ready + " remaining=" + instance.RemainingTicks);
					var order = new Order(powerKey, player.PlayerActor, Target.FromCell(world, info.TargetCell), false) { ExtraData = uint.MaxValue };
					manager.ResolveOrder(player.PlayerActor, order);
				}
			}

			if (fired && ticks % info.LogEvery == 0)
			{
				// 2026-11-26 (Cash Bounty proof): the player's cash, so a bounty payout shows as a step
				var logPlayer = world.Players.FirstOrDefault(p => p.InternalName == info.Player);
				var resources = logPlayer?.PlayerActor.TraitOrDefault<PlayerResources>();
				if (resources != null)
					Log.Write("debug", "ScriptedSupportPower: tick " + ticks + " cash " + (resources.Cash + resources.Resources));

				var target = world.Map.CenterOfCell(info.TargetCell);
				foreach (var a in world.Actors.Where(x => !x.IsDead && info.Watch.Contains(x.Info.Name)))
				{
					var health = a.TraitOrDefault<IHealth>();
					var d = (a.CenterPosition - target).HorizontalLength;
					var cargo = a.TraitOrDefault<Cargo>();
					if (cargo != null)
						foreach (var p in cargo.Passengers)
						{
							// 2026-11-26 (A1 Ambulance heal): which ChangesHealth traits of the passenger are enabled (Delay tells them apart: barracks 3, ambulance 6)
							var heals = "";
							foreach (var t in p.TraitsImplementing<ITick>().Where(t => t.GetType().Name == "ChangesHealth"))
							{
								var ti = t.GetType().GetProperty("Info")?.GetValue(t);
								var delay = ti?.GetType().GetField("Delay")?.GetValue(ti);
								var pct = ti?.GetType().GetField("PercentageStep")?.GetValue(ti);
								var off = t is IDisabledTrait dt && dt.IsTraitDisabled;
								if (!off)
									heals += " on(delay " + delay + ", pct " + pct + ")";
							}

							Log.Write("debug", "ScriptedSupportPower: tick " + ticks + " " + a.Info.Name + " holds " + p.Info.Name + " id " + p.ActorID + " hp " + p.Trait<IHealth>().HP + "/" + p.Trait<IHealth>().MaxHP
								+ " heals" + (heals.Length == 0 ? " none enabled" : heals));
						}

					var turret = a.TraitsImplementing<Turreted>().FirstOrDefault();
						var ammo = a.TraitsImplementing<AmmoPool>().FirstOrDefault();
					Log.Write("debug", "ScriptedSupportPower: tick " + ticks + " " + a.Info.Name + " id " + a.ActorID + " dist " + d + " alt " + a.CenterPosition.Z
						+ (health != null ? " hp " + health.HP + "/" + health.MaxHP : "")
						+ (turret != null ? " turret yaw " + turret.WorldOrientation.Yaw.Angle : "")
						+ (a.TraitOrDefault<IFacing>() is IFacing bodyFacing ? " body facing " + bodyFacing.Facing.Angle : "") // 2026-11-26 (Battlemaster hull turn)
						+ " owner " + a.Owner.InternalName // 2026-11-26 (A1 capture proof)
							+ (ammo != null ? " ammo " + ammo.CurrentAmmoCount + "/" + ammo.Info.Ammo : ""));
				}
			}

			if (ticks >= info.RunTicks)
				Game.Exit();
		}
	}
}
