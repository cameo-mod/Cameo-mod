#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Test only (network match of the Bomb Truck's disguise and fuse): both clients log the sync hash every HashEvery ticks and each truck's state whenever",
		"it changes; each human client gives its own player's orders through the network; the client that draws moves its camera over the trucks.",
		"NetWarn lines say, for each warning of a lit fuse, whether this client's player passes the sight test the warning sound is gated by.",
		"NetName lines say what this client's player reads when pointing at the truck.")]
	public class BombNetInfo : TraitInfo
	{
		public readonly string Gla = "Multi1";
		public readonly string Usa = "Multi0";
		public readonly int HashEvery = 100;
		public readonly int EndTick = 3000;

		public override object Create(ActorInitializer init) { return new BombNet(this); }
	}

	public class BombNet : ITick, IWorldLoaded
	{
		// the map's own actor names: five trucks of the GLA player (t6 stands where the USA player cannot see) and one of the GLA computer player
		static readonly string[] TruckNames = { "t1", "t2", "t3", "t4", "t6", "bt" };

		// the fuse's blink is private and drawing only: it is set to BlinkTicks on each warning, on every client
		static readonly FieldInfo Blink = typeof(GeneralsFuse).GetField("blink", BindingFlags.NonPublic | BindingFlags.Instance);
		int shots;

		readonly BombNetInfo info;
		readonly Dictionary<string, string> last = new();
		readonly Dictionary<string, string> lastView = new();
		readonly Dictionary<string, string> lastName = new();
		IReadOnlyDictionary<string, Actor> named;
		WorldRenderer renderer;
		bool left;

		public BombNet(BombNetInfo info)
		{
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr) { renderer = wr; }

		static void Say(World w, string s) { Log.Write("debug", "NetPlayer: tick " + w.WorldTick + " " + s); }

		Actor Named(string name)
		{
			return named != null && named.TryGetValue(name, out var a) && !a.IsDead && a.IsInWorld ? a : null;
		}

		void ITick.Tick(Actor self)
		{
			var w = self.World;
			var t = w.WorldTick;
			named ??= w.WorldActor.Trait<SpawnMapActors>().Actors;

			if (t % info.HashEvery == 0)
				Log.Write("debug", "NetHash tick " + t + " hash " + w.SyncHash());

			Check(w, t);

			if (t >= info.EndTick && !left)
			{
				left = true;
				Say(w, "END");
				Game.RunAfterTick(Game.Exit);
				return;
			}

			var me = w.LocalPlayer;
			if (me == null)
				return;

			if (me.InternalName == info.Gla)
				Sync.RunUnsynced(w, () => PlayGla(w, t));
			else if (me.InternalName == info.Usa)
				Sync.RunUnsynced(w, () => PlayUsa(w, t));

			Sync.RunUnsynced(w, () => Look(w, t));
		}

		// reads only. NetTruck lines come from the simulation and must be the same on both clients; NetView is what this client's player sees.
		void Check(World w, int t)
		{
			foreach (var name in TruckNames)
			{
				if (named == null || !named.TryGetValue(name, out var a))
					continue;

				var alive = !a.IsDead && a.IsInWorld;
				var state = "alive=0";
				var view = "gone";
				if (alive)
				{
					var engine = a.Trait<Disguise>();
					var mine = a.Trait<GeneralsDisguise>();
					var fuse = a.Trait<GeneralsFuse>();
					state = "alive=1 disguised=" + (engine.Disguised ? 1 : 0) +
						" as=" + (engine.Disguised ? engine.AsActor.Name : "-") +
						" asplayer=" + (engine.Disguised ? engine.AsPlayer.InternalName : "-") +
						" changing=" + (mine.Changing ? 1 : 0) +
						" held=" + (mine.Held ? 1 : 0) +
						" lit=" + (fuse.IsTraitDisabled ? 0 : 1);
					view = "fooled=" + (mine.ViewerIsFooled(a) ? 1 : 0);

					// the tooltip the mouse would show this client's player
					var tip = a.TraitsImplementing<ITooltip>().FirstOrDefault(Exts.IsTraitEnabled);
					var viewer = w.RenderPlayer;
					if (tip != null && viewer != null)
					{
						var key = tip.TooltipInfo.TooltipForPlayerStance(tip.Owner.RelationshipWith(viewer));
						var reads = FluentProvider.TryGetMessage(key, out var words) ? words : key;
						if (!lastName.TryGetValue(name, out var had) || had != reads)
						{
							lastName[name] = reads;
							Log.Write("debug", "NetName tick " + t + " " + name + " reads=" + reads);
						}
					}

					// this trait ticks before the trucks do, so a full blink is the warning given in the tick before
					if ((int)Blink.GetValue(fuse) == fuse.Info.BlinkTicks)
					{
						var seen2 = !w.FogObscures(a);
						Log.Write("debug", "NetWarn tick " + t + " " + name + " seen=" + (seen2 ? 1 : 0));
						if (w.LocalPlayer != null && w.LocalPlayer.InternalName == info.Usa && renderer != null && shots < 6)
						{
							shots++;
							Say(w, "picture warning " + name + " seen=" + (seen2 ? 1 : 0));
							Game.TakeScreenshot();
						}
					}
				}

				if (!last.TryGetValue(name, out var before) || before != state)
				{
					last[name] = state;
					Log.Write("debug", "NetTruck tick " + t + " " + name + " " + state + (alive ? " at=" + a.Location : ""));
				}

				if (!lastView.TryGetValue(name, out var seen) || seen != view)
				{
					lastView[name] = view;
					Log.Write("debug", "NetView tick " + t + " " + name + " " + view);
				}
			}
		}

		void Disguise(World w, string truck, string model)
		{
			Give(w, "GeneralsDisguise", truck, model);
		}

		void Give(World w, string order, string actor, string target)
		{
			var a = Named(actor);
			var at = target == null ? null : Named(target);
			if (a == null || (target != null && at == null))
			{
				Say(w, "no order " + order + " " + actor + " " + target + ": actor gone");
				return;
			}

			w.IssueOrder(at == null ? new Order(order, a, false) : new Order(order, a, Target.FromActor(at), false));
			Say(w, "order " + order + " " + actor + " " + (target ?? "-"));
		}

		void Move(World w, string actor, CPos cell)
		{
			var a = Named(actor);
			if (a == null)
			{
				Say(w, "no order Move " + actor + ": actor gone");
				return;
			}

			w.IssueOrder(new Order("Move", a, Target.FromCell(w, cell), false));
			Say(w, "order Move " + actor + " " + cell);
		}

		void PlayGla(World w, int t)
		{
			if (t == 150)
				for (var i = 1; i <= 4; i++)
					Disguise(w, "t" + i, "m" + i);

			// t1 drives, disguised, onto an enemy building: the disguise drops near it, the fuse lights there and it blows up
			if (t == 300)
				Give(w, "Attack", "t1", "target");

			// t3 is detonated while disguised, in sight of both players; t4 drives into a sentry drone's detection
			if (t == 600)
			{
				Give(w, "GrantConditionOnDeploy", "t3", null);
				Move(w, "t4", new CPos(58, 28));
			}

			// t6 is detonated where the USA player sees nothing: that client must not get the warning
			if (t == 900)
				Give(w, "GrantConditionOnDeploy", "t6", null);

			// t4 leaves the detector: it must put the same disguise on again by itself, with no order
			if (t == 1500)
				Move(w, "t4", new CPos(36, 28));
		}

		void PlayUsa(World w, int t)
		{
			// t2 is destroyed while disguised, by the other player's orders
			if (t == 450)
			{
				Give(w, "ForceAttack", "k1", "t2");
				Give(w, "ForceAttack", "k2", "t2");
			}
		}

		// camera and selection belong to this client alone: they make the drawing code of the disguise run on a client that draws
		void Look(World w, int t)
		{
			if (renderer == null)
				return;

			// one picture per scene: the camera stays on that truck for the second before the picture is taken
			foreach (var (at, truck) in Pictures)
			{
				var before = truck == "t3" || truck == "t6" ? 90 : 30;
				if (t < at - before || t > at)
					continue;

				var subject = Named(truck);
				if (subject != null && t == at - before)
					Watch(w, subject, true);

				if (t == at)
				{
					Say(w, "picture " + truck + (subject == null ? " (gone)" : ""));
					Game.TakeScreenshot();
				}

				return;
			}

			if (t % 60 == 1)
			{
				var alive = TruckNames.Select(Named).Where(a => a != null).ToArray();
				if (alive.Length > 0)
					Watch(w, alive[t / 60 % alive.Length], t / 60 % 2 == 0);
			}
		}

		// bt is the computer ally's truck: the USA client's picture of it must show the truck. The long windows on t3 and t6 hold the camera for the warnings.
		static readonly (int Tick, string Truck)[] Pictures =
			{ (260, "t4"), (350, "t1"), (420, "bt"), (680, "t3"), (980, "t6"), (1100, "t4"), (2200, "t4") };

		void Watch(World w, Actor a, bool select)
		{
			renderer.Viewport.Center(a.CenterPosition);
			w.Selection.Clear();
			if (select)
				w.Selection.Add(a);
		}
	}
}
