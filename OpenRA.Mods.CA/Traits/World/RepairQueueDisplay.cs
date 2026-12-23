#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.CA.Traits
{
	public enum RepairQueueState { ToPad, Approaching, Waiting, Repairing, Rearming, NoFunds, DepotOff, Blocked }

	// REPAIR-QUEUE-HUMAN-01 (P3): what the display says, without a world.
	public static class RepairQueueShow
	{
		// A picture of a queue is this old at most. A place that got worse is explained for the second time span.
		public const int RefreshTicks = 10;
		public const int MovedBackTicks = 75;
		public const int KeepTicks = 250;

		public static bool IsOld(int madeTick, int tick) => tick < madeTick || tick - madeTick >= RefreshTicks;

		public static RepairQueueState StateOf(bool holder, bool onPad, bool damaged, bool depotWorks, bool hasFunds, bool blocked, bool standing)
		{
			if (onPad)
			{
				if (!damaged)
					return RepairQueueState.Rearming;

				if (!depotWorks)
					return RepairQueueState.DepotOff;

				return hasFunds ? RepairQueueState.Repairing : RepairQueueState.NoFunds;
			}

			if (blocked)
				return RepairQueueState.Blocked;

			if (holder)
				return RepairQueueState.ToPad;

			return standing ? RepairQueueState.Waiting : RepairQueueState.Approaching;
		}

		// Until when a worse place is explained. before = 0: the unit was not in the last picture.
		public static int MovedBackUntil(int before, int place, int until, int tick)
		{
			if (before == 0 || place < before)
				return 0;

			return place > before ? tick + MovedBackTicks : until;
		}

		// Whose depots a view may ask about: its own team's. Full vision asks about all.
		public static bool MayAsk(bool fullVision, bool team) => fullVision || team;

		// Whether a view may know which unit or depot this is and how it fares. Own ones always. Everything else only while it is really seen.
		// The engine treats somebody who has lost or only watches as everybody's ally. That does not count here, so from the view of such
		// a player only his own team is known.
		public static bool MayKnow(bool fullVision, bool own, bool team, bool spectating, bool seen) =>
			fullVision || own || (seen && (team || !spectating));

		// The list has just enough row widgets to fill its height at every scroll position, whatever the length of the queue.
		public static int PoolSize(int listHeight, int rowHeight) => (listHeight + rowHeight - 1) / rowHeight + 1;

		// The place in the queue (from 0) that the first of them shows.
		public static int FirstRow(int scrolled, int rowHeight, int count, int pool) => Math.Clamp(scrolled / rowHeight, 0, Math.Max(0, count - pool));

		// The price of one repair step, as the engine's Resupply charges it.
		public static int StepCost(int hpPerStep, int unitCost, int valuePercentage, int maxHp)
		{
			var value = (long)unitCost * valuePercentage;
			return value == 0 || maxHp <= 0 ? 0 : (int)Math.Max(1, hpPerStep * value / (maxHp * 100L));
		}
	}

	// What may be said about one unit, kept for one viewer and one picture of the queue. Whether the viewer may know it is asked at every
	// look, and without that right nothing is read and nothing is kept.
	public sealed class RepairQueueDetail
	{
		(string Name, string Status, string Label)? kept;
		object keptFor;
		int keptTick;

		public (string Name, string Status, string Label)? Of<T>(bool known, object viewer, int tick, T unit, Func<T, (string Name, string Status, string Label)> read)
		{
			if (!known)
				kept = null;
			else if (kept == null || !ReferenceEquals(keptFor, viewer) || keptTick != tick)
			{
				kept = read(unit);
				keptFor = viewer;
				keptTick = tick;
			}

			return kept;
		}
	}

	// One line of the list, as the viewer of this moment may read it.
	public readonly record struct RepairQueueLine(string Name, string Status, Color Color);

	// A picture of one depot's queue: who is at which place, for every viewer the same. It says nothing about the units.
	public sealed class RepairQueueView
	{
		public Actor Depot { get; internal set; }
		public int Count => Order.Count;
		internal List<RepairPadVisit> Order;
		internal int Tick;
		internal readonly Dictionary<uint, int> Places = new();
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Shows selected units and depots their repair queue. Display only.")]
	public class RepairQueueDisplayInfo : TraitInfo, IRulesetLoaded, Requires<RepairPadServiceInfo>
	{
		public readonly string Font = "TinyBold";
		public readonly Color Color = Color.White;

		[Desc("Position of the text relative to the center of the unit or depot.")]
		public readonly WVec Offset = new(0, 640, 0);

		public override object Create(ActorInitializer init) { return new RepairQueueDisplay(init.Self, this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (!Game.ModData.GetOrCreate<Fonts>().FontList.ContainsKey(Font))
				throw new YamlException($"Font '{Font}' is not listed in the mod.yaml's Fonts section");
		}
	}

	// REPAIR-QUEUE-HUMAN-01 (P3). Reads RepairPadService and never changes it, gives no orders and has no synced state, so every
	// client may show something else. Only selected units and depots that are on the screen cost anything, and only while somebody queues.
	// Texts are made only for units that are shown, and only after the viewer of this moment was found to be allowed to read them.
	public class RepairQueueDisplay : IRenderAnnotations
	{
		// One unit that is or was shown.
		sealed class Shown
		{
			public RepairPadVisit Visit;
			public int Place;
			public int Count;
			public int Tick;
			public int MovedBackUntil;
			public readonly RepairQueueDetail Detail = new();
		}

		[FluentReference("count")]
		const string TitleText = "repair-queue-title";

		[FluentReference("place", "count", "status")]
		const string PlaceText = "repair-queue-place";

		[FluentReference("time")]
		const string ToPadText = "repair-queue-to-pad";

		[FluentReference("time")]
		const string ApproachingText = "repair-queue-approaching";

		[FluentReference]
		const string WaitingText = "repair-queue-waiting";

		[FluentReference]
		const string RepairingText = "repair-queue-repairing";

		[FluentReference]
		const string RearmingText = "repair-queue-rearming";

		[FluentReference]
		const string NoFundsText = "repair-queue-no-funds";

		[FluentReference]
		const string DepotOffText = "repair-queue-depot-off";

		[FluentReference]
		const string BlockedText = "repair-queue-blocked";

		[FluentReference("status")]
		const string MovedBackText = "repair-queue-moved-back";

		[FluentReference]
		const string OtherUnitText = "repair-queue-other-unit";

		readonly RepairQueueDisplayInfo info;
		readonly World world;
		readonly RepairPadService service;
		readonly Dictionary<uint, RepairQueueView> views = new();
		readonly Dictionary<uint, Shown> shown = new();
		readonly Dictionary<uint, (int Count, string Text)> titles = new();
		readonly Func<Shown, (string Name, string Status, string Label)> describe;
		string otherUnit;
		int nextCleaning;

		public RepairQueueDisplay(Actor self, RepairQueueDisplayInfo info)
		{
			this.info = info;
			world = self.World;
			service = self.Trait<RepairPadService>();
			describe = Describe;
		}

		// The queue of the depot, if it is the only thing selected, is on the screen and may be seen now. null = nothing to show.
		public RepairQueueView SelectedDepot(WorldRenderer wr)
		{
			if (!service.InUse || world.Selection.Actors.Count != 1)
				return null;

			var depot = world.Selection.Actors.First();
			return IsShown(wr, depot) && service.CountOf(depot) > 0 && MayShow(depot, Viewer()) ? ViewOf(depot) : null;
		}

		// Ask again for every frame: the viewer or what he sees may have changed, also while the game is paused.
		public RepairQueueLine LineAt(RepairQueueView view, int index)
		{
			var visit = view.Order[index];

			// It has left the queue since the picture was made.
			if (visit.Unit.IsDead || service.VisitOf(visit.Unit) != visit)
				return new RepairQueueLine("", "", info.Color);

			var viewer = Viewer();
			return DetailOf(ShownAt(visit, index + 1, view.Count, view.Tick), viewer) is { } detail
				? new RepairQueueLine(detail.Name, detail.Status, visit.Unit.OwnerColor())
				: new RepairQueueLine(otherUnit ??= FluentProvider.GetMessage(OtherUnitText), "", info.Color);
		}

		public string TitleOf(Actor depot)
		{
			var count = service.CountOf(depot);
			if (!titles.TryGetValue(depot.ActorID, out var title) || title.Count != count)
				titles[depot.ActorID] = title = (count, FluentProvider.GetMessage(TitleText, "count", count));

			return title.Text;
		}

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (service.InUse)
			{
				Clean(world.WorldTick);
				return Ui.WidgetsVisible ? Labels(wr) : Enumerable.Empty<IRenderable>();
			}

			views.Clear();
			shown.Clear();
			titles.Clear();
			return Enumerable.Empty<IRenderable>();
		}

		bool IRenderAnnotations.SpatiallyPartitionable => false;

		IEnumerable<IRenderable> Labels(WorldRenderer wr)
		{
			var viewer = Viewer();
			var alone = world.Selection.Actors.Count == 1;
			foreach (var actor in world.Selection.Actors)
			{
				if (!IsShown(wr, actor))
					continue;

				var text = LabelOf(actor, viewer, alone);
				if (text != null)
					yield return new TextAnnotationRenderable(Game.Renderer.Fonts[info.Font], actor.CenterPosition + info.Offset, 0, info.Color, text);
			}
		}

		string LabelOf(Actor actor, Player viewer, bool alone)
		{
			if (service.VisitOf(actor) is { } visit)
			{
				var depot = visit.Host;
				if (depot.IsDead || !MayAsk(depot.Owner, viewer) || !MayKnow(actor, viewer) || (actor.Owner != viewer && !MayKnow(depot, viewer)))
					return null;

				if ((alone ? Alone(visit) : InView(visit)) is { } unit)
					return DetailOf(unit, viewer)?.Label;

				// It lost the pad before it joined again, or it has joined since the last picture.
				return service.IsSuspended(actor, depot) ? FluentProvider.GetMessage(BlockedText) : null;
			}

			return service.CountOf(actor) > 0 && MayShow(actor, viewer) ? TitleOf(actor) : null;
		}

		// The player whose view this is. null = full vision, which only somebody who watches or has finished can choose.
		Player Viewer() => world.RenderPlayer ?? (world.LocalPlayer is { Spectating: false } player ? player : null);

		// Without the engine's rule that a spectator is everybody's ally. The shared view of all players lists its allies itself.
		static bool IsTeam(Player owner, Player viewer) => owner == viewer || (viewer.NonCombatant
			? viewer.AlliedPlayersMask.Overlaps(owner.PlayerMask)
			: owner.AlliedPlayersMask.Overlaps(viewer.PlayerMask));

		static bool MayAsk(Player owner, Player viewer) => RepairQueueShow.MayAsk(viewer == null, viewer != null && IsTeam(owner, viewer));

		static bool MayKnow(Actor actor, Player viewer) => viewer == null || RepairQueueShow.MayKnow(false, actor.Owner == viewer,
			IsTeam(actor.Owner, viewer), viewer.Spectating, actor.CanBeViewedByPlayer(viewer));

		static bool MayShow(Actor depot, Player viewer) => MayAsk(depot.Owner, viewer) && MayKnow(depot, viewer);

		static bool IsShown(WorldRenderer wr, Actor actor)
		{
			if (actor.IsDead || !actor.IsInWorld)
				return false;

			var at = wr.ScreenPxPosition(actor.CenterPosition);
			var from = wr.Viewport.TopLeft;
			var to = wr.Viewport.BottomRight;
			return at.X >= from.X && at.Y >= from.Y && at.X <= to.X && at.Y <= to.Y;
		}

		RepairQueueView ViewOf(Actor depot)
		{
			var tick = world.WorldTick;
			if (views.TryGetValue(depot.ActorID, out var last) && !RepairQueueShow.IsOld(last.Tick, tick))
				return last;

			var view = new RepairQueueView { Depot = depot, Tick = tick, Order = service.QueueOf(depot) };
			for (var i = 0; i < view.Order.Count; i++)
				view.Places[view.Order[i].Unit.ActorID] = i + 1;

			views[depot.ActorID] = view;
			return view;
		}

		// Pictures and units nobody has looked at for a while go.
		void Clean(int tick)
		{
			if (tick < nextCleaning)
				return;

			nextCleaning = tick + RepairQueueShow.KeepTicks;
			foreach (var id in views.Where(v => tick - v.Value.Tick > RepairQueueShow.KeepTicks).Select(v => v.Key).ToList())
				views.Remove(id);

			foreach (var id in shown.Where(s => tick - s.Value.Tick > RepairQueueShow.KeepTicks).Select(s => s.Key).ToList())
				shown.Remove(id);

			titles.Clear();
		}

		// For one selected unit its place is counted; the queue is not put in order for it.
		Shown Alone(RepairPadVisit visit)
		{
			var tick = world.WorldTick;
			if (shown.TryGetValue(visit.Unit.ActorID, out var last) && last.Visit == visit && !RepairQueueShow.IsOld(last.Tick, tick))
				return last;

			var place = service.PlaceOf(visit.Unit, visit.Host);
			return place > 0 ? ShownAt(visit, place, service.CountOf(visit.Host), tick) : null;
		}

		Shown InView(RepairPadVisit visit)
		{
			var view = ViewOf(visit.Host);
			return view.Places.TryGetValue(visit.Unit.ActorID, out var place) ? ShownAt(visit, place, view.Count, view.Tick) : null;
		}

		Shown ShownAt(RepairPadVisit visit, int place, int count, int tick)
		{
			var id = visit.Unit.ActorID;
			if (!shown.TryGetValue(id, out var unit) || unit.Visit != visit)
				shown[id] = unit = new Shown { Visit = visit };

			if (unit.Place != place || unit.Tick != tick)
			{
				unit.MovedBackUntil = RepairQueueShow.MovedBackUntil(unit.Place, place, unit.MovedBackUntil, tick);
				unit.Place = place;
				unit.Count = count;
				unit.Tick = tick;
			}

			return unit;
		}

		(string Name, string Status, string Label)? DetailOf(Shown unit, Player viewer) =>
			unit.Detail.Of(MayKnow(unit.Visit.Unit, viewer), viewer, unit.Tick, unit, describe);

		// Only RepairQueueDetail calls this, after the viewer was found to be allowed to know the unit.
		(string Name, string Status, string Label) Describe(Shown shownUnit)
		{
			var visit = shownUnit.Visit;
			var state = StateOf(visit, Viewer());
			var status = StatusOf(state, visit.Eta, world.WorldTick < shownUnit.MovedBackUntil);
			var label = state is RepairQueueState.Waiting or RepairQueueState.Approaching
				? FluentProvider.GetMessage(PlaceText, "place", shownUnit.Place, "count", shownUnit.Count, "status", status)
				: status;

			return (NameOf(visit.Unit), status, label);
		}

		RepairQueueState StateOf(RepairPadVisit visit, Player viewer)
		{
			var unit = visit.Unit;
			var health = unit.TraitOrDefault<IHealth>();
			var repairs = visit.Host.TraitsImplementing<RepairsUnits>().FirstOrDefault(r => !r.IsTraitDisabled && !r.IsTraitPaused);

			// Another player's money is not shown.
			var hasFunds = (viewer != null && unit.Owner != viewer) || HasFunds(unit, repairs, health);
			var damaged = health is { DamageState: > DamageState.Undamaged }
				&& unit.Info.TraitInfoOrDefault<RepairableInfo>()?.RepairActors.Contains(visit.Host.Info.Name) == true;

			// Without a free cell the unit waits where it is.
			return RepairQueueShow.StateOf(visit.Holder, visit.HandedOver, damaged, repairs != null, hasFunds,
				visit.Eta >= RepairEta.Never || service.IsSuspended(unit, visit.Host), visit.Cell == null || visit.Cell == unit.Location);
		}

		static bool HasFunds(Actor unit, RepairsUnits repairs, IHealth health)
		{
			var money = unit.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
			if (money == null || repairs == null || health == null)
				return true;

			var ownStep = unit.Info.TraitInfoOrDefault<RepairableInfo>()?.HpPerStep ?? 0;
			var cost = unit.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			var step = RepairQueueShow.StepCost(ownStep > 0 ? ownStep : repairs.Info.HpPerStep, cost, repairs.Info.ValuePercentage, health.MaxHP);
			return money.GetCashAndResources() >= step;
		}

		// The time is the way to the depot at the speed of now. It says why another unit goes first, not when the repair is done.
		string StatusOf(RepairQueueState state, int eta, bool movedBack)
		{
			var status = state switch
			{
				RepairQueueState.ToPad => FluentProvider.GetMessage(ToPadText, "time", WidgetUtils.FormatTime(eta, false, world.Timestep)),
				RepairQueueState.Approaching => FluentProvider.GetMessage(ApproachingText, "time", WidgetUtils.FormatTime(eta, false, world.Timestep)),
				RepairQueueState.Waiting => FluentProvider.GetMessage(WaitingText),
				RepairQueueState.Repairing => FluentProvider.GetMessage(RepairingText),
				RepairQueueState.Rearming => FluentProvider.GetMessage(RearmingText),
				RepairQueueState.NoFunds => FluentProvider.GetMessage(NoFundsText),
				RepairQueueState.DepotOff => FluentProvider.GetMessage(DepotOffText),
				_ => FluentProvider.GetMessage(BlockedText),
			};

			return movedBack && state is (RepairQueueState.Waiting or RepairQueueState.Approaching)
				? FluentProvider.GetMessage(MovedBackText, "status", status)
				: status;
		}

		static string NameOf(Actor unit)
		{
			var tooltip = unit.Info.TraitInfos<TooltipInfo>().FirstOrDefault(t => t.EnabledByDefault);
			return tooltip != null ? FluentProvider.GetMessage(tooltip.Name) : unit.Info.Name;
		}
	}
}
