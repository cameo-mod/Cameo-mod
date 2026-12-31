#region Copyright & License Information
/*
 * Test tree only: the shared Tunnel Network proof. Clicks as the player's cursor would (the highest order that accepts the target),
 * and writes to debug.log who is inside, outside or dead. Not part of any pull request.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[TraitLocation(SystemActors.World)]
	public sealed class ScriptedTunnelProbeInfo : TraitInfo
	{
		public readonly string[] Actors = Array.Empty<string>();
		public readonly string[] Steps = Array.Empty<string>();
		public readonly int RunTicks = 1800;

		public override object Create(ActorInitializer init) { return new ScriptedTunnelProbe(this); }
	}

	public sealed class ScriptedTunnelProbe : ITick
	{
		readonly ScriptedTunnelProbeInfo info;
		readonly Dictionary<string, Actor> named = new();
		int tick;
		string pending;

		public ScriptedTunnelProbe(ScriptedTunnelProbeInfo info)
		{
			this.info = info;
		}

		static void Say(string text)
		{
			Log.Write("debug", "TP: " + text);
		}

		void ITick.Tick(Actor self)
		{
			var world = self.World;
			tick++;
			if (tick == 1)
				foreach (var entry in info.Actors)
				{
					var parts = entry.Split('=');
					var at = parts[1].Split(':');
					var cell = new CPos(Exts.ParseInt32Invariant(at[2]), Exts.ParseInt32Invariant(at[3]));
					var actor = world.Actors.FirstOrDefault(a => a.IsInWorld && a.Owner.InternalName == at[0] && a.Info.Name == at[1] && a.Location == cell);
					if (actor == null)
						Say("NOACTOR " + entry);
					else
						named[parts[0]] = actor;
				}

			foreach (var step in info.Steps)
			{
				var words = step.Split(' ');
				if (Exts.ParseInt32Invariant(words[0]) != tick)
					continue;

				if (words[1] == "report")
				{
					Report(world);
					continue;
				}

				if (!named.TryGetValue(words[2], out var who) || who.IsDead || !who.IsInWorld)
				{
					Say("tick " + tick + " SKIPPED " + step);
					continue;
				}

				if (words[1] == "capturewhen")
				{
					pending = words[2] + " " + words[3];
					continue;
				}

				if (words[1] == "power")
				{
					var powers = who.Owner.PlayerActor.Trait<OpenRA.Mods.Common.Traits.SupportPowerManager>().Powers;
					var found = powers.TryGetValue("generalstunnelevacuate", out var p);
					Say("tick " + tick + " power " + words[2] + " owner " + who.Owner.InternalName + (found ? " listed, level " + p.GetLevel() + ", disabled " + p.Disabled + ", ready " + p.Ready : " not listed"));
					continue;
				}

				if (words[1] == "kill")
				{
					who.Kill(who);
					Say("tick " + tick + " step " + step);
					continue;
				}

				if (words[1] == "click")
					Click(world, who, named[words[3]], step);
				else if (words[1] == "deploy")
					Click(world, who, who, step);
				else if (words[1] == "order")
				{
					world.IssueOrder(new Order(words[3], who, false));
					Say("tick " + tick + " step " + step);
				}
				else if (words[1] == "sell")
				{
					world.IssueOrder(new Order("Sell", who, false));
					Say("tick " + tick + " step " + step);
				}
				else if (words[1] == "capture")
				{
					who.ChangeOwner(world.Players.First(p => p.InternalName == words[3]));
					Say("tick " + tick + " step " + step);
				}
			}

			if (pending != null)
			{
				var words = pending.Split(' ');
				var tunnel = named[words[0]];
				var cargo = tunnel.Trait<SharedCargo>();
				var coming = world.Actors.Any(a => a.IsInWorld && a.TraitOrDefault<SharedPassenger>()?.ReservedCargo == cargo);
				if (coming)
				{
					var old = tunnel.Owner;
					Say("tick " + tick + " a unit is stepping into " + words[0] + ": places set aside " + cargo.Manager.ReservedWeight);
					tunnel.ChangeOwner(world.Players.First(p => p.InternalName == words[1]));
					pending = null;
				}
			}

			if (tick == info.RunTicks)
			{
				Report(world);
				Say("END tick " + tick);
				Game.Exit();
			}
		}

		void Click(World world, Actor who, Actor at, string step)
		{
			var target = Target.FromActor(at);
			var choices = who.TraitsImplementing<IIssueOrder>()
				.SelectMany(trait => trait.Orders.Select(order => new { trait, order }))
				.OrderByDescending(x => x.order.OrderPriority);
			foreach (var choice in choices)
			{
				var modifiers = TargetModifiers.None;
				string cursor = null;
				if (!choice.order.CanTarget(who, target, ref modifiers, ref cursor))
					continue;

				var issued = choice.trait.IssueOrder(who, choice.order, target, false);
				if (issued != null)
					world.IssueOrder(issued);

				Say("tick " + tick + " " + step + " -> " + choice.order.OrderID + " cursor " + cursor);
				return;
			}

			Say("tick " + tick + " " + step + " -> no order");
		}

		/// <summary>Who of the named is where, and how many ride in each player's shared room.</summary>
		void Report(World world)
		{
			foreach (var player in world.Players.Where(p => p.InternalName == "Human" || p.InternalName == "Foe"))
			{
				var rooms = player.PlayerActor.TraitsImplementing<SharedCargoManager>().Where(m => m.Info.Type == "generalstunnel");
				foreach (var room in rooms)
					Say("tick " + tick + " room " + player.InternalName + " holds " + room.Cargo.Count + " set aside " + room.ReservedWeight);
			}

			foreach (var pair in named)
			{
				var a = pair.Value;
				var where = a.IsDead ? "dead" : !a.IsInWorld ? "inside" : "at " + a.Location.X + ":" + a.Location.Y + " " + a.Owner.InternalName;
				if (!a.IsDead && a.Info.HasTraitInfo<SharedCargoInfo>())
					where += " doing " + (a.CurrentActivity == null ? "nothing" : a.CurrentActivity.GetType().Name);

				Say("tick " + tick + " " + pair.Key + " " + where + (a.IsDead || !a.IsInWorld ? "" : " hp " + a.TraitOrDefault<IHealth>()?.HP));
			}
		}
	}
}
