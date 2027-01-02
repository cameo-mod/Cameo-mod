#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
#if CAMEO_DEV_LOGGING
using System.Diagnostics;
#endif
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

using PartBook = OpenRA.Mods.Cameo.Traits.BotModules.PartingBook<OpenRA.Actor>;
using PartEnd = OpenRA.Mods.Cameo.Traits.BotModules.PartingTerminal;
using IssueOrderToBotInfo = OpenRA.Mods.AS.Traits.IssueOrderToBotInfo;
using OrderTriggers = OpenRA.Mods.AS.Traits.OrderTriggers;

namespace OpenRA.Mods.Cameo.Traits
{
	// Shadows OpenRA.Mods.Common.Traits.ModularBotInfo/ModularBot (assembly order puts
	// Cameo before Common). Identical bot behaviour, plus per-module tick timing so the
	// cost of each bot module is measured in the AI logs instead of guessed.
	[Desc("Bot that uses BotModules. Times each module per tick and reports the totals.")]
	[TraitLocation(SystemActors.Player)]
	public sealed class ModularBotInfo : TraitInfo, IBotInfo
	{
		[FieldLoader.Require]
		[Desc("Internal id for this bot.")]
		public readonly string Type = null;

		[FluentReference]
		[Desc("Human-readable name this bot uses.")]
		public readonly string Name = null;

		[Desc("Minimum portion of pending orders to issue each tick (e.g. 5 issues at least 1/5th of all pending orders). " +
			"Excess orders remain queued for subsequent ticks.")]
		public readonly int MinOrderQuotientPerTick = 5;

		[Desc("Cameo-only: report per-module bot tick timings to the bot debug log every N ticks. 0 disables.")]
		public readonly int ModulePerfReportIntervalTicks = 1500;

		[Desc("Cameo-only: how many of the slowest modules to list in each timing report.")]
		public readonly int ModulePerfReportTop = 8;

		[Desc("Cameo-only, DEV builds: a module call or a whole bot tick over this many milliseconds writes one spike line (seat, module, GC delta). 0 disables.")]
		public readonly int ModuleSpikeLogMs = 50;

		[Desc("Cap on queued orders. Once full, the oldest deferred order is dropped —",
			"it refers to the stalest world state. Bounds memory when an action budget",
			"or lag keeps orders pending longer than producers emit them.")]
		public readonly int MaxQueuedOrders = 512;

		[Desc("Cameo-only: not offered in the lobby's bot lists. The type still exists for map-side bots, scripts",
			"and the A/B harness (the `fransbot` donor and the `classic` reference bot, maintainer 2026-09-28).")]
		public readonly bool HiddenInLobby = false;

		[Desc("Cameo-only (STAGGER_DESIGN_06): this bot type belongs to the round-robin family. When activated it registers",
			"with the BotRoundRobinScheduler and counts toward N, whatever RoundRobin says. Classic types leave it false.")]
		public readonly bool RoundRobinFamily = false;

		[Desc("Cameo-only (QW-B, STAGGER_DESIGN_06 section 15): this bot type gives its periodic modules a phase offset from its",
			"seat rank among the family bots, so several bots' timer bursts land on different ticks instead of one frame.",
			"Requires RoundRobinFamily. False keeps today's phases (the A/B control).")]
		public readonly bool SlotPhasedTimers = false;

		[Desc("Cameo-only (STAGGER_DESIGN_06): this bot type is gated. Its decision work runs only in its slot, once every N ticks.",
			"Requires RoundRobinFamily. False keeps the every-tick behaviour (the A/B control).")]
		public readonly bool RoundRobin = false;

		[Desc("Cameo-only (BWM step 6, M3-b): this owner's delivered attack notices are written to its team's danger feed (TeamBrain board).",
			"Off = no feed: the danger readers keep their own IBotRespondToAttack path. Readers switch on per module (DangerFeed*).")]
		public readonly bool DangerFeed01 = false;

		string IBotInfo.Type => Type;

		string IBotInfo.Name => Name;

		public override object Create(ActorInitializer init) { return new ModularBot(this, init); }
	}

	// U2 (Sol dispositions 0CB8EF18/6919D6E4/EB513352): the world-free registration
	// seam behind IBotOrderTracking — bound to the exact Order instance (Order uses
	// reference equality), refusing grouped orders whose gate rebuild would break
	// identity. Register BEFORE the FIFO can evict; terminal outcomes deliver once
	// and remove the registration — no leaks, no observer overwrite.
	// The accepted first scope is StartProduction only (Sol EB513352): other order
	// kinds are refused so callers fall back to plain QueueOrder and stay honest
	// rather than implying broader tracked-order coverage.
	public sealed class BotOrderDispositionTracker
	{
		public const string TrackedOrderString = "StartProduction";

		readonly Dictionary<Order, IBotOrderDisposition> byOrder = new();

		public bool Register(Order order, IBotOrderDisposition observer)
		{
			return order != null && observer != null && order.OrderString == TrackedOrderString &&
				order.GroupedActors == null && byOrder.TryAdd(order, observer);
		}

		// Non-terminal routing note — the order stays tracked.
		public void NotifyResident(Order order, BotOrderOutcome outcome)
		{
			if (order != null && byOrder.TryGetValue(order, out var observer))
				observer.OrderDisposition(order, outcome);
		}

		// Terminal outcome — delivers once and consumes the registration.
		public void NotifyTerminal(Order order, BotOrderOutcome outcome)
		{
			if (order != null && byOrder.Remove(order, out var observer))
				observer.OrderDisposition(order, outcome);
		}
	}

	public sealed partial class ModularBot : ITick, IBot, INotifyDamage, IBotOrderTracking, IBotSlotPhase, OpenRA.Mods.CA.IBotVisitClock,
		INotifyWinStateChanged, INotifyActorDisposing
	{
		public bool IsEnabled;

		readonly ModularBotInfo info;
		readonly World world;
		readonly CameoLogHub decisionHub; // BOT-DECISION-LOG-01: observation only; null sink in release.

		// BOT-DECISION-LOG-01: lease_conflict records are counted per lease and rate-limited by LeaseConflictLimiter (review fix round 2).
		readonly BotModules.LeaseConflictLimiter<Actor> leaseConflicts = new();
		int? leaseConflictSeat;

#if CAMEO_DEV_LOGGING
		// M2-d 3c (Fable commit-2 review A3): the DEV lines "ORDERGATE MCV refused / unattributed" are capped like the lease_conflict anomaly: the first line
		// of each (kind, issuer, order string) and every LeaseConflictLimiter.Every-th after it, with the running count. Keys = issuers x order strings (small).
		readonly Dictionary<(bool Refused, string Issuer, string OrderString), int> mcvGateLines = new();
#endif

		// AR-8: a queued order carries the context it was emitted under — the instanced issuer
		// (`Type@ordinal`, or a provider's ambient IssueAs name) and the attack-response flag.
		// The gate judges at ISSUE time, so the context travels with the order.
		readonly LinkedList<(Order Order, string Issuer, bool Emergency, BotModules.BotOrderStamps<Actor> Stamps, int EnqueuedTick)> orders = [];
		PartBook parts;
		PartBook.Ticket inFlightPart;
		bool drainingOrders;


		// M2-c step 2 (proof 04 R5): enqueue-to-dispatch latency per issuer, DEV only. Read by the DEV log, never by a decision.
#if CAMEO_DEV_LOGGING
		readonly DispatchLatencyWindow dispatchLatency = new();
		readonly List<DispatchLatencyRow> dispatchRows = new();
		long dispatchWindow = -1;
#endif

		OpenRA.Player player;
		IBotActionBudget actionBudget;

		// DEPLOY-AHEAD-01: modules that hold set-up units take them out of advance orders.
		IBotDeployHold[] deployHolds;

		IBotTick[] tickModules;
		IBotRespondToAttack[] attackResponseModules;

#if CAMEO_DEV_LOGGING
		// DEV-only per-module timing (compiled out of release): one entry per IBotTick module, per interval window and
		// cumulative for the game-end flush. A replayed engine module records one call per replayed BotTick.
		sealed class ModuleStat
		{
			public long Ticks;
			public long Calls;
			public long MaxTicks;
			public long Over10Ms;

			// 2c (a): uncapped 5 ms counts; the after-10 count skips the first 10 world ticks (PERF RULE: a start spike is excluded).
			public long Over5Ms;
			public long Over5MsAfter10;

			// 2c (b): bytes allocated inside the BotTick call. Thread = GC.GetAllocatedBytesForCurrentThread (exclusive per module: the
			// call spans never nest, so a parent never counts a child). Process = GC.GetTotalAllocatedBytes, which also sees the log
			// worker and other threads, so it is only a cross-check. Calls made after the game ended go to the Go* fields only.
			public long AllocBytes;
			public long AllocMaxBytes;
			public long AllocProcBytes;
			public long GoCalls;
			public long GoTicks;
			public long GoAllocBytes;

			// PERF-WARMUP-01 (record only, uncapped): JIT compilation on the sim thread inside the module's calls (JitInfo, current thread), total and inside
			// the calls of 5 ms or more after tick 10. Says whether a late spike was cold code. TimeSpan ticks.
			public long JitTicks;
			public long JitMethods;
			public long JitTicksOver5After10;

			// JIT-WARM-01: the same counters over every call after tick 10, the fast ones included.
			public long JitTicksAfter10;
			public long JitMethodsAfter10;
			public long TechScans;
			public long TechBytes;
		}

		readonly Dictionary<IBotTick, ModuleStat> moduleWindow = [];
		readonly Dictionary<IBotTick, ModuleStat> moduleTotal = [];
		int ticksSinceReport;

		// SPIKE-FRANS-01: the cost of the bot tick now running, so a spike line can split it into modules, order drain and the rest.
		long tickModuleTicks;
		readonly List<(string Name, long Ticks)> tickModuleCalls = [];

		// 2c (d): the bot's own overhead per visit = whole visit - modules - order drain (queue delivery, scheduler visit, probes, PerfSample).
		// No module timer sees it. Window and game totals; the game-over share is kept apart like the module allocation.
		long overheadWindowTicks;
		long overheadWindowVisits;
		long overheadWindowMaxTicks;
		long overheadTotalTicks;
		long overheadTotalVisits;
		long overheadTotalMaxTicks;
		long overheadGoTicks;
		long overheadGoWindowTicks;

		// A snapshot of the GC counters: a spike line says whether a collection ran inside the timed span (every AI shares the one process).
		readonly struct GcStamp
		{
			readonly long pauseTicks;
			readonly int gen0;
			readonly int gen1;
			readonly int gen2;
			readonly (long Count, long Bytes) tech;
			public long PauseUs => (GC.GetTotalPauseDuration().Ticks - pauseTicks) / 10;
			public (long Count, long Bytes) TechDelta()
			{
				var end = OpenRA.Mods.Common.Traits.TechTree.ScanTotals;
				return (end.Count - tech.Count, end.Bytes - tech.Bytes);
			}

			// PERF-WARMUP-01 (DEV, record only): this thread's JIT counters (System.Runtime.JitInfo, currentThread: true), so a timed span says how much
			// of it was compiling cold code on the sim thread. Other threads' compiles (tier-1 background, log worker) are not counted.
			readonly int jitMethods;
			readonly long jitTicks;

			GcStamp(long pauseTicks, int gen0, int gen1, int gen2, int jitMethods, long jitTicks)
			{
				tech = OpenRA.Mods.Common.Traits.TechTree.ScanTotals;
				this.pauseTicks = pauseTicks;
				this.gen0 = gen0;
				this.gen1 = gen1;
				this.gen2 = gen2;
				this.jitMethods = jitMethods;
				this.jitTicks = jitTicks;
			}

			public static GcStamp Now() => new(GC.GetTotalPauseDuration().Ticks, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
				(int)System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true), System.Runtime.JitInfo.GetCompilationTime(currentThread: true).Ticks);

			/// <summary>Methods this thread compiled since the stamp, and their compile time in TimeSpan ticks.</summary>
			public (int Methods, long Ticks) DeltaJit()
			{
				var now = Now();
				return (now.jitMethods - jitMethods, now.jitTicks - jitTicks);
			}

			public (int Gen0, int Gen1, int Gen2) DeltaCounts()
			{
				var now = Now();
				return (now.gen0 - gen0, now.gen1 - gen1, now.gen2 - gen2);
			}

			public string Since()
			{
				var now = Now();
				return string.Format(System.Globalization.CultureInfo.InvariantCulture, "gc[g0+{0} g1+{1} g2+{2} pause={3:F1} ms]",
					now.gen0 - gen0, now.gen1 - gen1, now.gen2 - gen2, TimeSpan.FromTicks(now.pauseTicks - pauseTicks).TotalMilliseconds);
			}
		}
#endif

		// U2: orders whose local routing is observed — see BotOrderDispositionTracker.
		readonly BotOrderDispositionTracker trackedOrders = new();

		// DESIGN §19.6, the order gate: every module's orders pass through QueueOrder, and ModularBot is the one that calls
		// each module, so it knows who is ordering. `issuer` is the instanced identity (`Type@N`) of the module running
		// now (null outside a module call); `emergency` is true inside an attack response. Instance ordinals live only
		// in attribution — verdicts compare TypeOf(issuer) to the type-named lease owner, so they can never desync.
		readonly BotModules.BotOrderGate<Actor> gate = new();
		readonly Dictionary<object, string> issuerOf = [];
		readonly Dictionary<string, ITransportOrderRefusal> transportReceivers = [];
		BotModules.TransportEvictions<Actor> transportEvictions;
		bool transportRecoveryClosed;
		string issuer;
		bool emergency;
		int gatePruneTick;

		public BotModules.BotOrderGate<Actor> OrderGate => gate;

		/// <summary>Orders dropped because the queue was full (MaxQueuedOrders): the oldest first.</summary>
		public int DroppedOrders { get; private set; }
#if CAMEO_DEV_LOGGING
		// DEV only (STAGGER_EVAL_PLAN_04 F-B): defend trigger -> reaction records. Trigger stamped at the damage notification
		// (source side, before any gating); reaction = first order queued by a squad/defence module afterwards.
		DefendReactionTracker defendReactions;
#endif

		IBotInfo IBot.Info => info;
		OpenRA.Player IBot.Player => player;

		// STAGGER_DESIGN_06: the seat is null for a bot outside the family, or when the scheduler trait is absent.
		BotRoundRobinScheduler scheduler;
		BotSeat seat;
		readonly Dictionary<string, IBotEventReceiver> receivers = [];

		public ModularBot(ModularBotInfo info, ActorInitializer init)
		{
			if (info.SlotPhasedTimers && !info.RoundRobinFamily)
				throw new YamlException($"Bot type '{info.Type}' sets SlotPhasedTimers without RoundRobinFamily.");
			if (info.RoundRobin && !info.RoundRobinFamily)
				throw new YamlException($"Bot type '{info.Type}' sets RoundRobin without RoundRobinFamily.");

			// A queue that holds nothing cannot drop or hold an order, and a quotient of 0 divides by zero: both fail at creation.
			if (info.MaxQueuedOrders <= 0)
				throw new YamlException($"Bot type '{info.Type}' sets MaxQueuedOrders {info.MaxQueuedOrders}; it must be above 0.");
			if (info.MinOrderQuotientPerTick <= 0)
				throw new YamlException($"Bot type '{info.Type}' sets MinOrderQuotientPerTick {info.MinOrderQuotientPerTick}; it must be above 0.");

			this.info = info;
			world = init.World;
			decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
		}

		/// <summary>This bot type counts toward the round-robin family (and so toward N_fam in the QW-B phase rule).</summary>
		public bool InRoundRobinFamily => info.RoundRobinFamily;

		// QW-B: an active bot whose type sets SlotPhasedTimers offsets its periodic modules by its seat rank.
		bool IBotSlotPhase.TryPhaseOf(int period, out int phase)
		{
			phase = 0;
			if (!IsEnabled || !info.SlotPhasedTimers || player == null)
				return false;

			return BotSlotPhase.TryOf(player, period, out phase);
		}

		public bool IsGated => seat != null && seat.Gated;

		/// <summary>The bot clock of section 8: the visit tick, the ticks elapsed since the previous visit, and whether a visit is running.</summary>
		public (int VisitTick, int Elapsed, bool InVisit) Clock =>
			scheduler != null ? scheduler.Core.ClockOf(seat, world.WorldTick) : (world.WorldTick, 1, true);

		/// <summary>
		/// The Post rule of 6.2 for a module ingress point. True: the event was queued to this bot's slot (or discarded and
		/// counted) and the caller must NOT deliver it. False: deliver it now, exactly as before.
		/// </summary>
		public bool TryDefer(Func<BotEvent> make) =>
			seat != null && scheduler.Core.Post(seat, make, world.WorldTick) != PostOutcome.DeliverNow;

		// 7.4: ModuleKey = seat + "<type>@<ordinal among the bot's receivers of that type>".
		public ModuleKey KeyOf(object module)
		{
			foreach (var kv in receivers)
				if (ReferenceEquals(kv.Value, module))
					return new ModuleKey(player.InternalName, kv.Key);

			return new ModuleKey(player.InternalName, "");
		}

		public bool CanResolveModule(ModuleKey key) => receivers.ContainsKey(key.Module);

		/// <summary>Queued dispositions that met no binding (after a load, 7.2). Counted, never an error.</summary>
		public long DispositionUnmatched { get; private set; }

		// 7.2: dispositions produced by the every-tick DrainOrders (Phase Done or Off) are queued to the slot; one produced
		// inside the bot's own Running phase (QueueOrderTracked from a module) is delivered now, exactly as before.
		void NotifyDisposition(bool terminal, Order order, BotOrderOutcome outcome)
		{
			if (order == null)
				return;

			if (seat == null || !seat.Gated || !TryDefer(() => OrderDispositionEvent.From(order, outcome, terminal, ++seat.TrackingSerial)))
				DeliverDisposition(order, outcome, terminal);
		}

		void DeliverDisposition(Order order, BotOrderOutcome outcome, bool terminal)
		{
			if (terminal)
				trackedOrders.NotifyTerminal(order, outcome);
			else
				trackedOrders.NotifyResident(order, outcome);
		}

		/// <summary>The player's enabled bot, or null (a player actor carries one ModularBot per bot type; one is activated).</summary>
		public static ModularBot ActiveOf(OpenRA.Player p)
		{
			foreach (var b in p.PlayerActor.TraitsImplementing<ModularBot>())
				if (b.IsEnabled)
					return b;

			return null;
		}

		// Called by the host's player creation code
		public void Activate(OpenRA.Player p)
		{
			// Bot logic is not allowed to affect world state, and can only act by issuing orders
			// These orders are recorded in the replay, so bots shouldn't be enabled during replays
			if (p.World.IsReplay)
				return;

			IsEnabled = true;
			player = p;
			ArmDangerFeed(p);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				defendReactions = new DefendReactionTracker(p.InternalName, line => Log.Write("perf", line));
#endif
			tickModules = p.PlayerActor.TraitsImplementing<IBotTick>().ToArray();
			actionBudget = p.PlayerActor.TraitsImplementing<IBotActionBudget>().FirstEnabledTraitOrDefault();
			attackResponseModules = p.PlayerActor.TraitsImplementing<IBotRespondToAttack>().ToArray();
			foreach (var t in tickModules)
			{
				var label = BotIssuer.Of(t, p.PlayerActor);
				issuerOf[t] = label;
				if (t is ITransportOrderRefusal transport)
					transportReceivers[label] = transport;
			}
			foreach (var t in attackResponseModules)
				issuerOf.TryAdd(t, BotIssuer.Of(t, p.PlayerActor));
			foreach (var ibe in p.PlayerActor.TraitsImplementing<IBotEnabled>())
				ibe.BotEnabled(this);

			var ordinals = new Dictionary<string, int>();
			foreach (var r in p.PlayerActor.TraitsImplementing<IBotEventReceiver>())
			{
				var typeName = r.GetType().Name;
				ordinals.TryGetValue(typeName, out var ordinal);
				ordinals[typeName] = ordinal + 1;
				receivers[typeName + "@" + ordinal] = r;
			}

			if (info.RoundRobinFamily)
			{
				scheduler = p.World.WorldActor.TraitOrDefault<BotRoundRobinScheduler>();
				seat = scheduler?.Register(p, this, info.RoundRobin);
			}

			RegisterModuleLog(p);
		}

		void IBot.QueueOrder(Order order)
		{
			// DEPLOY-AHEAD-01 (row deploy_ahead_01): a unit that is set up is left out of advance orders.
			deployHolds ??= player.PlayerActor.TraitsImplementing<IBotDeployHold>().ToArray();
			foreach (var hold in deployHolds)
			{
				order = hold.WithoutHeld(order);
				if (order == null)
					return;
			}

			// The ambient scope wins: a provider emitting inside another module's call charges itself
			// (BotIssuer.IssueAs), otherwise the module ticking now is the issuer. `emergency` rides along —
			// it describes the emission context, not the world state at issue.
			var by = BotIssuer.Current ?? issuer;
#if CAMEO_DEV_LOGGING
			OpenRA.Mods.CA.Traits.BotModules.SquadOrderDoor.DevTag(order);
#endif
			Enqueue((Order: order, Issuer: by, Emergency: emergency, Stamps: CaptureStamps(by, order), EnqueuedTick: world.WorldTick));
		}

		// U2: identical routing to QueueOrder plus a disposition registration bound to the
		// exact Order instance before the FIFO can evict anything. A failed registration
		// (null args, grouped order, already-tracked instance) queues nothing extra —
		// callers fall back to plain QueueOrder and stay honest about observability.
		bool IBotOrderTracking.QueueOrderTracked(Order order, IBotOrderDisposition observer)
		{
			if (!trackedOrders.Register(order, observer))
				return false;

			var by = BotIssuer.Current ?? issuer;
			Enqueue((Order: order, Issuer: by, Emergency: emergency, Stamps: CaptureStamps(by, order), EnqueuedTick: world.WorldTick));
			return true;
		}

		// P-a admission only. Caller wiring follows separately. No current-holder ticket manufacture.
		internal bool EnqueuePart(Order order, Actor actor, BotLease issued)
		{
			var by = BotIssuer.Current ?? issuer;
			if (by == null || actor == null || order == null || order.Subject != actor || order.GroupedActors != null
				|| BotIssuer.TypeOf(by) != issued.Owner || issued.Purpose == BotLeasePurpose.Idle
				|| BotUnitLeases.Of(player) is not BotModules.BotUnitLeaseRegistry registry)
				return false;

			var book = registry.PartingQueue(info.MaxQueuedOrders, issued.Owner);
			if (book == null || (parts != null && book != parts))
				return false;

			parts = book;
			var part = book.Reserve(actor, issued, world.WorldTick);
			if (part == null)
				return false;

			try
			{
				Enqueue((order, by, emergency, CaptureStamps(by, order), world.WorldTick), part);
				return part.Node != null;
			}
			catch
			{
				if (part.Node != null && !part.Closed)
				{
					var attached = (LinkedListNode<(Order, string, bool, BotModules.BotOrderStamps<Actor>, int)>)part.Node;
					if (attached.List == orders)
						orders.Remove(attached);
					book.Close(part, PartEnd.Aborted, world.WorldTick);
				}

				throw;
			}
			finally
			{
				if (part.Node == null)
					book.Close(part, PartEnd.Aborted, world.WorldTick);
			}
		}

		void Enqueue((Order Order, string Issuer, bool Emergency, BotModules.BotOrderStamps<Actor> Stamps, int EnqueuedTick) item, PartBook.Ticket part = null)
		{
#if CAMEO_DEV_LOGGING
			var squadOrder = BotModules.TransportOrderAdmission.SquadShadowLane(item.Issuer, false);
			if (squadOrder)
				SquadShadowQueueCount.Enqueue();

			var shadowIndex = RecordAdmissionShadow(item.Order, item.Issuer, item.Emergency,
				part != null, squadOrder, item.Stamps, item.EnqueuedTick);
#endif
			while (orders.Count >= info.MaxQueuedOrders)
			{
				var eviction = parts?.Detach(orders.First);
				var dropped = orders.First.Value;
#if CAMEO_DEV_LOGGING
				squadShadowSamples?.Complete(orders.First, "evicted");
				if (decisionHub?.Join is { } joinEviction)
					joinEviction.End(player, joinEviction.Take(orders.First), "evicted", dropped.Order, dropped.Issuer);
#endif
				orders.RemoveFirst();
				DroppedOrders++;
				if (eviction != null)
					parts.Close(eviction, PartEnd.Evicted, world.WorldTick);
				RecordTransportEviction(dropped.Order, dropped.Issuer, dropped.Stamps);
				NotifyDisposition(true, dropped.Order, BotOrderOutcome.RefusedLocally);
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI {player.InternalName}: ORDERGATE DROPPED {dropped.Issuer ?? "?"} queued {dropped.Order.OrderString} (queue full {info.MaxQueuedOrders}; tick {world.WorldTick})");
#endif
			}

			if (part != null && !parts.Matches(part, world.WorldTick))
				return;

			var node = orders.AddLast(item);
			if (part != null)
			{
				try
				{
					parts.Attach(node, part);
				}
				catch
				{
					orders.Remove(node);
					throw;
				}
			}

#if CAMEO_DEV_LOGGING
			if (shadowIndex >= 0)
				squadShadowSamples.Bind(shadowIndex, node);
			decisionHub?.Join?.LogEnqueue(node, player, item.Order, item.Issuer);
#endif
			if (moduleLogOn)
				CountQueuedOrder(item.Issuer);
			NotifyDisposition(false, item.Order, BotOrderOutcome.LocallyQueued);
#if CAMEO_DEV_LOGGING
			defendReactions?.Reaction(world.WorldTick, BotIssuer.TypeOf(item.Issuer));
			if (moduleLogOn)
				NoteOrderSource(item.Order, item.Issuer);
#endif
		}

		/// <summary>
		/// UBA-CORE-02-STALE: at QUEUE time, the (token, revision) of every lease the issuer's own module type holds on the order's units. Null when the row
		/// (stale_order_guard) is off, there is no registry (classic), the order has no issuer, or the issuer holds none of the units: the common order allocates nothing.
		/// </summary>
		BotModules.BotOrderStamps<Actor> CaptureStamps(string by, Order order)
		{
			if (by == null || BotUnitLeases.Of(player) is not BotModules.BotUnitLeaseRegistry registry || !registry.StaleOrderGuardOn)
				return null;

			BotModules.BotOrderStamps<Actor> stamps = null;
			void Take(Actor unit)
			{
				if (unit == null || !BotModules.BotOrderGroup.UnitInScope(unit, player))
					return;

				var lease = ((IBotUnitLeases)registry).LeaseOf(unit);
				if (BotModules.BotOrderStale.Captures(by, lease))
					(stamps ??= new BotModules.BotOrderStamps<Actor>()).Add(unit, BotModules.BotOrderStale.Stamp(lease.Value));
			}

			if (order.GroupedActors == null)
				Take(order.Subject);
			else
				foreach (var unit in order.GroupedActors)
					Take(unit);

			return stamps;
		}

#if CAMEO_DEV_LOGGING
		internal int StrictSquadWouldDrop { get; private set; }
		internal int StrictTransportWouldRefuseMembers { get; private set; }

		SquadManagerBotModuleCA squadShadowManager;
		string squadShadowManagerIssuer;
		BotModules.SquadShadowSamples squadShadowSamples;

		internal BotModules.SquadShadowAccounting SquadShadowQueueCount;
		internal BotModules.SquadShadowCounts SquadShadowNavy;
		internal BotModules.SquadShadowCounts SquadShadowAircraft;
		internal BotModules.SquadShadowCounts SquadShadowModuleSingle;
		internal BotModules.SquadShadowCounts SquadShadowModuleGroup;
		internal BotModules.SquadShadowCounts SquadShadowAmbientSingle;
		internal BotModules.SquadShadowCounts SquadShadowAmbientGroup;

		internal BotModules.SquadShadowSamples SquadShadowSamples => squadShadowSamples;

		int RecordAdmissionShadow(Order order, string by, bool urgent, bool parting, bool squad,
			BotModules.BotOrderStamps<Actor> stamps, int tick)
		{
			var group = order.GroupedActors;
			var transport = !parting && BotModules.TransportOrderAdmission.OrderIssuer(by, order.OrderString, group != null) != null;
			if (!transport && !squad)
				return -1;

			var registry = BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry;
			if (squad && !SquadShadowQueueCount.Classify(urgent, parting, registry?.SquadShadowReady == true, tick))
				return -1;

			bool Missing(Actor unit) => BotModules.BotOrderGroup.UnitInScope(unit, player) &&
				BotModules.TransportOrderAdmission.CapturedStamp(stamps, unit) == null;

			if (transport && registry?.TransportAdmissionReady == true)
			{
				if (group == null)
					StrictTransportWouldRefuseMembers += Missing(order.Subject) ? 1 : 0;
				else
					foreach (var member in group)
						if (Missing(member))
							StrictTransportWouldRefuseMembers++;

				return -1;
			}

			// Measure the same original-order predicate as ARM, including its nonemergency scope.
			if (!squad)
				return -1;

			if (squadShadowManagerIssuer != by)
			{
				squadShadowManagerIssuer = by;
				squadShadowManager = null;
				foreach (var module in tickModules)
					if (module is SquadManagerBotModuleCA manager && issuerOf.TryGetValue(module, out var label) && label == by)
					{
						squadShadowManager = manager;
						break;
					}
			}

			var missing = 0;
			var underFire = false;
			var navy = false;
			var aircraft = false;
			void Observe(Actor unit)
			{
				if (!BotModules.BotOrderGroup.UnitInScope(unit, player))
					return;

				if (BotModules.TransportOrderAdmission.CapturedStamp(stamps, unit) == null)
					missing++;

				if (!underFire && squadShadowManager?.ShadowHasActiveFireResponse(unit) == true)
					underFire = true;
				if (!navy && squadShadowManager?.ShadowIsNaval(unit) == true)
					navy = true;
				if (!aircraft && unit.Info.HasTraitInfo<AircraftInfo>())
					aircraft = true;
			}

			if (group == null)
				Observe(order.Subject);
			else
				foreach (var member in group)
					Observe(member);

			var ambient = BotIssuer.Current == by;
			if (ambient && group == null)
				SquadShadowAmbientSingle.Count(underFire);
			else if (ambient)
				SquadShadowAmbientGroup.Count(underFire);
			else if (group == null)
				SquadShadowModuleSingle.Count(underFire);
			else
				SquadShadowModuleGroup.Count(underFire);

			if (navy)
				SquadShadowNavy.Count(underFire);
			if (aircraft)
				SquadShadowAircraft.Count(underFire);

			if (missing == 0)
				return -1;

			StrictSquadWouldDrop++;
			squadShadowSamples ??= BotModules.SquadShadowSamples.For(world);
			return squadShadowSamples.Reserve(player.PlayerActor.ActorID, tick, by, order.OrderString,
				group?.Length ?? 1, missing, underFire);
		}
#endif

		void RecoverTransportMember(Actor unit, string issuerType, BotModules.BotLeaseStamp? stamp,
			IBotUnitLeases leases, ITransportOrderRefusal receiver)
		{
			if (unit == null || (!unit.IsDead && !BotModules.BotOrderGroup.UnitInScope(unit, player)))
				return;

			// A dead actor can still be in the issuer's membership. The registry owns dead-lease cleanup.
			var lease = unit.IsDead ? null : leases.LeaseOf(unit);
			var recovery = BotModules.TransportOrderAdmission.Recovery(issuerType, lease, stamp);
			if (recovery == BotModules.TransportRecovery.Ignore)
				return;

			if (recovery == BotModules.TransportRecovery.ReleaseAndRemove &&
				!leases.Release(unit, lease.Value.Owner, lease.Value.Token))
				return;

			receiver.TransportOrderRefused(unit);
		}

		void RecordTransportEviction(Order order, string by, BotModules.BotOrderStamps<Actor> stamps)
		{
			if (transportRecoveryClosed || player.WinState == WinState.Lost)
				return;

			var group = order.GroupedActors;
			var issuerType = BotModules.TransportOrderAdmission.OrderIssuer(by, order.OrderString, group != null);
			if (issuerType == null ||
				BotUnitLeases.Of(player) is not BotModules.BotUnitLeaseRegistry registry || !registry.StrictTransportOrdersOn ||
				!transportReceivers.ContainsKey(by))
				return;

			// Enqueue can be called from inside a receiver's own walker loop.
			void Record(Actor unit)
			{
				if (unit == null || (!unit.IsDead && !BotModules.BotOrderGroup.UnitInScope(unit, player)))
					return;

				transportEvictions ??= new();
				transportEvictions.Add(new(unit, by, issuerType, BotModules.TransportOrderAdmission.CapturedStamp(stamps, unit)));
			}

			if (group == null)
				Record(order.Subject);
			else
				foreach (var member in group)
					Record(member);
		}

		void DrainTransportEvictions()
		{
			var notices = transportEvictions;
			var count = notices?.Count ?? 0;
			if (count == 0)
				return;

			var registry = BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry;
			for (var i = 0; i < count && notices.Count != 0; i++)
			{
				var member = notices.Take();
				if (registry?.StrictTransportOrdersOn == true &&
					transportReceivers.TryGetValue(member.Issuer, out var receiver))
					RecoverTransportMember(member.Unit, member.IssuerType, member.Stamp, registry, receiver);
			}
		}

		void CloseTransportRecovery()
		{
			transportRecoveryClosed = true;
			transportEvictions?.Clear();
			transportEvictions = null;
			transportReceivers.Clear();
		}

		void INotifyWinStateChanged.OnPlayerWon(OpenRA.Player winner) { }

		void INotifyWinStateChanged.OnPlayerLost(OpenRA.Player loser)
		{
			if (loser == player)
				CloseTransportRecovery();
		}

		void INotifyActorDisposing.Disposing(Actor self) => CloseTransportRecovery();

		void RecoverTransportRefusals(GatePlan plan, BotModules.BotOrderStamps<Actor> stamps)
		{
			if (plan.TransportIssuer == null || !transportReceivers.TryGetValue(plan.Issuer, out var receiver) ||
				BotUnitLeases.Of(player) is not BotModules.BotUnitLeaseRegistry registry || !registry.StrictTransportOrdersOn)
				return;

			foreach (var m in plan.Members)
				if (m.Verdict is BotModules.BotOrderVerdict.Refuse or BotModules.BotOrderVerdict.Stale)
					RecoverTransportMember(m.Unit, plan.TransportIssuer,
						BotModules.TransportOrderAdmission.CapturedStamp(stamps, m.Unit), registry, receiver);

			if (plan.DutyHeld != null)
				foreach (var (unit, _) in plan.DutyHeld)
					RecoverTransportMember(unit, plan.TransportIssuer,
						BotModules.TransportOrderAdmission.CapturedStamp(stamps, unit), registry, receiver);
		}

		/// <summary>UBA-CORE-02-STALE: orders (members) dropped at the gate because the issuer's lease on the unit was replaced after the order was queued.</summary>
		public int StaleOrders { get; private set; }

		/// <summary>One judged member of an order: its holder, token and mission revision as read when the order was evaluated (UBA-CORE-01b, UBA-CORE-02-STALE).</summary>
		sealed record GateMember(Actor Unit, Order Order, string Holder, long HolderToken, BotModules.BotOrderVerdict Verdict, int HolderRevision = 0)
		{
			/// <summary>M2-d: the unit is an MCV and the switch McvSingleIssuer is on (false whenever the switch is off).</summary>
			public bool Mcv { get; init; }
			public bool TransportRefused { get; init; }
		}

		/// <summary>The result of evaluating an order against the leases, with NOTHING changed yet: the order to issue (null = it dies at the gate) and every judged member.</summary>
		sealed record GatePlan(string Issuer, bool Emergency, Order Gated, List<GateMember> Members)
		{
			/// <summary>Set by the commit: lease-ended events and LeaseLost callbacks, run after the order is dispatched.</summary>
			public Action AfterDispatch;
			public bool Withdrawn { get; init; }
			public string TransportIssuer { get; init; }

			/// <summary>WIRE-FIX-01 A1: the unit whose own ability order passed without a lease check (stamped and counted by RECORD, never by the evaluation).</summary>
			public Actor SelfAbilityPassed { get; init; }

			/// <summary>WIRE-FIX-01 A1: the unit whose own ability order was inside its gap and so took the ordinary lease verdict.</summary>
			public Actor SelfAbilityInGap { get; init; }

			/// <summary>ARMY-ONE-ISSUER-01 B2: the members dropped because a squad-manager duty holds them, with the reason (counted and logged by RECORD). Null = none.</summary>
			public List<(Actor Unit, string Why)> DutyHeld { get; init; }
		}

		/// <summary>
		/// UBA-CORE-01b (USER handoff section 8): the order gate runs in this order, and a deferred order changes NOTHING.
		/// evaluate without mutating, check the action budget, revalidate the exact holder and token, commit the lease change,
		/// dispatch, notify (lease-ended events and LeaseLost callbacks, only after the order is out), record (counters, decision-log lease_conflict, crossed-order note). Judges every unit order at ISSUE time (AR-8).
		/// </summary>
		BotModules.BotDispatchResult GateAndDispatch((Order Order, string Issuer, bool Emergency, BotModules.BotOrderStamps<Actor> Stamps, int EnqueuedTick) item) => BotModules.BotOrderDispatch.Run(
			() => GateEvaluate(item.Issuer, item.Emergency, item.Order, item.Stamps),
			plan =>
			{
#if CAMEO_DEV_LOGGING
				if (plan.Gated == null)
					joinDispatch.Recorder?.End(player, joinDispatch.Serial, plan.Withdrawn ? "withdrawn" : "refused", item.Order, item.Issuer);
#endif
				return plan.Gated == null;
			},
			GateHoldersUnchanged,
			() => actionBudget == null || actionBudget.TryConsumeActions(),
			plan =>
			{
				var committed = GateCommitLeases(plan);
#if CAMEO_DEV_LOGGING
				// M2-e: the committed takeover is the claim; counted per taken unit at the door site of the queued order. A unit of an emergency order that goes out
				// with no holder and no takeover is counted too. Each unit that goes out on Allow is also asked what strict arming (the issuer as a migrated lane)
				// would say; that answer is only counted. Observation only.
				if (committed)
				{
					var strictAsk = (BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry)?.Info;
					foreach (var m in plan.Members)
					{
						if (m.Verdict == BotModules.BotOrderVerdict.Preempt)
							OpenRA.Mods.CA.Traits.BotModules.SquadOrderDoor.DevNoteTakeover(item.Order, m.Holder != null);
						else if (m.Verdict == BotModules.BotOrderVerdict.Allow)
						{
							if (item.Emergency && m.Holder == null)
								OpenRA.Mods.CA.Traits.BotModules.SquadOrderDoor.DevNoteEmergencyUnclaimed(item.Order);

							if (strictAsk != null && BotModules.BotOrderGate<Actor>.Decide(item.Issuer, m.Holder, strictAsk.EnforceAtOrderGate, item.Emergency,
								strictAsk.EmergencyModules, true) == BotModules.BotOrderVerdict.Refuse)
								OpenRA.Mods.CA.Traits.BotModules.SquadOrderDoor.DevNoteShadowRefusal(item.Order);
						}
					}
				}
#endif
				return committed;
			},
			plan =>
			{
				if (inFlightPart != null)
					inFlightPart.Entered = true;

				world.IssueOrder(plan.Gated);
				if (inFlightPart != null)
					inFlightPart.Returned = true;
#if CAMEO_DEV_LOGGING
				squadShadowSamples?.Complete(joinDispatch.Node, "dispatched");
				joinDispatch.Recorder?.End(player, joinDispatch.Serial, "issued", plan.Gated, item.Issuer);
#endif
			},
			plan => plan.AfterDispatch?.Invoke(),
			plan =>
			{
				GateRecord(plan);
				RecoverTransportRefusals(plan, item.Stamps);
			});

#if CAMEO_DEV_LOGGING
		(IssuerJoinRecorder Recorder, long Serial, object Node) joinDispatch;

		// Nested drains restore the outer trace even on a refusal, deferral or exception.
		readonly struct DispatchTrace : IDisposable
		{
			readonly ModularBot bot;
			readonly (IssuerJoinRecorder Recorder, long Serial, object Node) prior;

			internal DispatchTrace(ModularBot bot, IssuerJoinRecorder recorder, long serial, object node)
			{
				this.bot = bot;
				prior = bot.joinDispatch;
				bot.joinDispatch = (recorder, serial, node);
			}

			public void Dispose() => bot.joinDispatch = prior;
		}
#endif

		/// <summary>
		/// DESIGN §19.6: a unit order from a module that does not hold the unit's lease is refused when the registry
		/// enforces, counted when it only watches; an emergency (an attack response from a listed module) takes the unit
		/// over. Units without a lease, orders on buildings and bots without a registry (`classic`) pass untouched.
		/// A grouped order (a null Subject with a GroupedActors array) resolves per member, so every member is judged
		/// on its own lease: refused members are stripped and the order is rebuilt over the survivors (AR-1). PURE: it reads
		/// leases and writes nothing, so an order the budget defers can be evaluated again next tick without a trace.
		/// </summary>
		GatePlan GateEvaluate(string issuer, bool emergency, Order order, BotModules.BotOrderStamps<Actor> stamps)
		{
			BotModules.BotUnitLeaseRegistry registry = null;
			var registryResolved = false;
			var members = new List<GateMember>();
			if (SquadManagerBotModuleCA.TpWithdrawn(order) ||
				!BotModules.EngineerBotModule.SpyOrderValid(order))
				return new GatePlan(issuer, emergency, null, members) { Withdrawn = true };

			var transportIssuer = BotModules.TransportOrderAdmission.OrderIssuer(issuer, order.OrderString, order.GroupedActors != null);
			string strictTransportIssuer = null;
			Actor selfAbilityPassed = null, selfAbilityInGap = null;
			List<(Actor Unit, string Why)> dutyHeld = null;

			// Judges one member on its own lease. The registry lookup runs once per order and only when a judgeable member
			// exists (dead, foreign-owned and non-moving members pass through unjudged, BotOrderGroup.UnitInScope). Resolved at
			// use time, never cached across calls: the registry is conditional (AR-6 lesson).
			bool Passes(Actor unit, Order o)
			{
				if (!BotModules.BotOrderGroup.UnitInScope(unit, player))
					return true;

				if (!registryResolved)
				{
					registryResolved = true;
					registry = BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry;
					if (registry?.StrictTransportOrdersOn == true)
						strictTransportIssuer = transportIssuer;
				}

				if (registry == null)
					return true;

				// ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer): a LISTED issuer's order for a unit that a squad-manager duty holds at a rank it may not take is dropped. Reads only;
				// RECORD counts it. Unlisted issuers (the squad manager included) pass on to their lease verdict unchanged.
				if (DutyHeldBy(issuer, unit) is { } dutyWhy)
				{
					(dutyHeld ??= new List<(Actor Unit, string Why)>()).Add((unit, dutyWhy));
					return false;
				}

				if (o.Subject == unit && o.GroupedActors == null
					&& IsTransportSelfUnload(issuer, o.OrderString, unit.Info.HasTraitInfo<CargoInfo>()))
				{
					if (((IBotUnitLeases)registry).LeaseOf(unit) is BotLease flight &&
						flight.Owner == nameof(SquadManagerBotModuleCA) && flight.Purpose == BotLeasePurpose.Mission &&
						player.PlayerActor.TraitsImplementing<SquadManagerBotModuleCA>().Any(m => m.OwnsDrop(unit)))
					{
						members.Add(new GateMember(unit, o, flight.Owner, flight.Token, BotModules.BotOrderVerdict.Refuse, flight.Revision));
						return false;
					}

					return true;
				}

				// WIRE-FIX-01 A1 (row self_ability_orders): the unit's own armed ability order passes without a lease check, at most once per gap on that unit.
				// Reads only: the stamp and the counts are written by GateRecord, so a deferred order leaves no trace. Inside the gap the ordinary verdict below decides.
				var ri = registry.Info;
				if (ri.SelfAbilityOrders.Count > 0 && o.Subject == unit && o.GroupedActors == null
					&& BotModules.BotSelfAbility.Candidate(issuer, o.OrderString, o.Target.Type != TargetType.Invalid, false, unit == player.PlayerActor,
						ri.SelfAbilityOrders, o.OrderString != BotModules.BotSelfAbility.DeployOrder || IsUndeployed(unit)))
				{
					if (BotModules.BotSelfAbility.GapOpen(registry.LastSelfAbilityPass(unit), world.WorldTick, ri.SelfAbilityMinGapTicks))
					{
						selfAbilityPassed = unit;
						return true;
					}

					selfAbilityInGap = unit;
				}

				var lease = ((IBotUnitLeases)registry).LeaseOf(unit);

				// UBA-CORE-02-STALE: the issuer still holds the unit, but under another lease or mission than when this order was queued: drop it.
				// Only a stamp captured at queue time is judged, so the row being off (no stamps) leaves the gate exactly as it was.
				if (stamps != null && stamps.TryGet(unit, out var stamp) && BotModules.BotOrderStale.IsStale(issuer, lease, stamp))
				{
					members.Add(new GateMember(unit, o, lease?.Owner, lease?.Token ?? 0, BotModules.BotOrderVerdict.Stale, lease?.Revision ?? 0));
					return false;
				}

				// M2-d (switch McvSingleIssuer): while on, only the MCV expansion manager may order an MCV. A foreign issuer is refused here, before the lease
				// verdict, so neither a lease it holds nor an emergency lets it through. A null issuer passes on (RECORD counts it as McvUnattributed). Off = no set read.
				var mcvArmed = registry.McvSingleIssuerOn;
				var mcv = mcvArmed && registry.IsMcvType(unit.Info);
				if (BotModules.BotOrderGate<Actor>.McvForeignIssuer(mcvArmed, mcv, issuer))
				{
					members.Add(new GateMember(unit, o, lease?.Owner, lease?.Token ?? 0, BotModules.BotOrderVerdict.Refuse, lease?.Revision ?? 0) { Mcv = true });
					return false;
				}

				if (strictTransportIssuer != null && BotModules.TransportOrderAdmission.Refuses(strictTransportIssuer, lease,
					BotModules.TransportOrderAdmission.CapturedStamp(stamps, unit)))
				{
					members.Add(new GateMember(unit, o, lease?.Owner, lease?.Token ?? 0, BotModules.BotOrderVerdict.Refuse, lease?.Revision ?? 0) { TransportRefused = true });
					return false;
				}

				var verdict = BotModules.BotOrderGate<Actor>.Decide(issuer, lease?.Owner, ri.EnforceAtOrderGate, emergency, ri.EmergencyModules, registry.IsMigratedLane(issuer));
				members.Add(new GateMember(unit, o, lease?.Owner, lease?.Token ?? 0, verdict, lease?.Revision ?? 0) { Mcv = mcv });
				return verdict != BotModules.BotOrderVerdict.Refuse;
			}

			Order gated;
			var group = order.GroupedActors;
			if (group == null)
				gated = Passes(order.Subject, order) ? order : null;
			else
			{
				var (survivors, filtered) = BotModules.BotOrderGroup.Filter(group, unit => Passes(unit, order));
				gated = !filtered ? order : survivors.Length == 0 ? null : BotModules.BotOrderGroup.RebuildWithMembers(order, survivors);
			}

			return new GatePlan(issuer, emergency, gated, members) { SelfAbilityPassed = selfAbilityPassed, SelfAbilityInGap = selfAbilityInGap, TransportIssuer = strictTransportIssuer, DutyHeld = dutyHeld };
		}

		// WIRE-FIX-01 A1 (Sonnet e229aa26 C4): GrantConditionOnDeploy is a toggle, so the pass is given in the deploy direction only: every enabled deploy trait of the unit is undeployed.
		// INFANTRY-DEPLOY-01 step 1 _02 (Orchestrator ruling, USER 2026-12-22): a unit whose toggle is sent periodically or when idle stays out, and so does a unit whose deploy trait does not undeploy on move.
		static bool IsUndeployed(Actor unit)
		{
			foreach (var order in unit.Info.TraitInfos<IssueOrderToBotInfo>())
			{
				if (order.OrderName == BotModules.BotSelfAbility.DeployOrder && (order.OrderTrigger & (OrderTriggers.Periodically | OrderTriggers.BecomingIdle)) != 0)
					return false;
			}

			var any = false;
			foreach (var deploy in unit.TraitsImplementing<GrantConditionOnDeploy>())
			{
				if (deploy.IsTraitDisabled)
					continue;

				if (deploy.DeployState != DeployState.Undeployed || !deploy.Info.UndeployOnMove)
					return false;

				any = true;
			}

			return any;
		}

		/// <summary>Revalidation after the budget check: every judged unit is still held by the exact holder and token it was judged against.</summary>
		bool GateHoldersUnchanged(GatePlan plan)
		{
			if (plan.Members.Count == 0)
				return true;

			var leases = BotUnitLeases.Of(player);
			foreach (var m in plan.Members)
			{
				var lease = leases?.LeaseOf(m.Unit);
				if (lease?.Owner != m.Holder || (lease?.Token ?? 0) != m.HolderToken || (lease?.Revision ?? 0) != m.HolderRevision)
					return false;
			}

			return true;
		}

		/// <summary>
		/// COMMIT: the only lease change of the gate: an emergency order takes the units over, the whole group at once or not at all.
		/// Runs after the budget said yes and the holders were revalidated. NOTHING is announced here: the old holders hear about it after dispatch (plan.AfterDispatch).
		/// False = the takeover could not be made (token counter exhausted): the order is NOT dispatched.
		/// </summary>
		bool GateCommitLeases(GatePlan plan)
		{
			var preempts = new List<Actor>();
			foreach (var m in plan.Members)
				if (m.Verdict == BotModules.BotOrderVerdict.Preempt)
					preempts.Add(m.Unit);

			if (preempts.Count == 0)
				return true;

			var registry = BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry;
			if (registry == null || !registry.CommitPreemptions(preempts, BotIssuer.TypeOf(plan.Issuer), BotLeasePurpose.Emergency, registry.Info.EmergencyLeaseTicks, out var afterDispatch))
				return false;

			plan.AfterDispatch = afterDispatch;
			return true;
		}

		/// <summary>RECORD: counters, the decision-log anomaly and the crossed-order note, once, for an order that was issued or died at the gate (never for a deferred one).</summary>
		void GateRecord(GatePlan plan)
		{
			// A recalled attack never entered lease arbitration.
			if (plan.Withdrawn)
				return;

			if (plan.DutyHeld != null)
				foreach (var (unit, why) in plan.DutyHeld)
					RecordDutyHeld(plan.Issuer, unit, why);

			if (plan.Members.Count == 0 && plan.SelfAbilityPassed == null)
				return;

			var registry = BotUnitLeases.Of(player) as BotModules.BotUnitLeaseRegistry;
			if (registry == null)
				return;

			// WIRE-FIX-01 A1: the pass is stamped here, once the order is out (reason self_ability); a candidate inside its gap that the lease verdict refused is counted as self_ability_capped.
			if (plan.SelfAbilityPassed != null && plan.Gated != null)
				registry.NoteSelfAbilityPass(plan.SelfAbilityPassed);

			if (plan.SelfAbilityInGap != null && plan.Gated == null)
				registry.NoteSelfAbilityCapped();

			var ri = registry.Info;
			foreach (var m in plan.Members)
			{
				if (m.Verdict == BotModules.BotOrderVerdict.Stale)
				{
					// Counted and logged once per dropped member; it is not a lease conflict (the issuer is the holder), so the gate's pair counters stay untouched.
					StaleOrders++;
					RecordLeaseConflict(BotModules.BotOrderVerdict.Stale, plan.Issuer, m.Holder, m.HolderToken, m.Unit, m.Order);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI {player.InternalName}: ORDERGATE STALE {plan.Issuer ?? "?"} queued {m.Order.OrderString} for {m.Unit.Info.Name} {m.Unit.ActorID} under an older lease; now token {m.HolderToken} rev {m.HolderRevision} (tick {world.WorldTick})");
#endif
					continue;
				}

				// M2-d: the same MCV rule the evaluation applied (m.Mcv is false whenever the switch is off), counted as McvForeignRefused or McvUnattributed.
				var mcvArmed = registry.McvSingleIssuerOn;
				var (verdict, first) = gate.Judge(plan.Issuer, m.Holder, ri.EnforceAtOrderGate, plan.Emergency, ri.EmergencyModules, registry.IsMigratedLane(plan.Issuer), mcvArmed, m.Mcv, m.TransportRefused);
#if CAMEO_DEV_LOGGING
				// A3: capped per (kind, issuer, order string): line 1, then every LeaseConflictLimiter.Every-th, with the running count (the counters stay exact).
				var mcvRefusedLine = BotModules.BotOrderGate<Actor>.McvForeignIssuer(mcvArmed, m.Mcv, plan.Issuer);
				if (mcvRefusedLine || (mcvArmed && m.Mcv && plan.Issuer == null))
				{
					var mcvLineKey = (mcvRefusedLine, plan.Issuer, m.Order.OrderString);
					var mcvLines = mcvGateLines.GetValueOrDefault(mcvLineKey) + 1;
					mcvGateLines[mcvLineKey] = mcvLines;
					if (mcvLines == 1 || mcvLines % BotModules.LeaseConflictLimiter<Actor>.Every == 0)
					{
						if (mcvRefusedLine)
						{
							if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
								Log.Write("debug", $"AI {player.InternalName}: ORDERGATE MCV refused {plan.Issuer} {m.Order.OrderString} {m.Unit.Info.Name} {m.Unit.ActorID} (tick {world.WorldTick}; held by {m.Holder ?? "none"}; line {mcvLines} of this kind, issuer and order)");
						}
						else if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI {player.InternalName}: ORDERGATE MCV unattributed {m.Order.OrderString} {m.Unit.Info.Name} {m.Unit.ActorID} (tick {world.WorldTick}; held by {m.Holder ?? "none"}; line {mcvLines} of this kind, issuer and order)");
					}
				}
#endif
				if (m.Holder == null && leaseConflicts.Tracked > 0)
					leaseConflicts.Forget((long)m.Unit.ActorID); // the lease ended: its conflict tally ends with it
				if (verdict != BotModules.BotOrderVerdict.Allow)
					RecordLeaseConflict(verdict, plan.Issuer, m.Holder, m.HolderToken, m.Unit, m.Order);
				if (first)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI {player.InternalName}: ORDERGATE {verdict.ToString().ToUpperInvariant()} {plan.Issuer ?? "?"} ordered {m.Unit.Info.Name} {m.Unit.ActorID} ({m.Order.OrderString}) held by {m.Holder} (tick {world.WorldTick}; first of this pair)");
#endif
				}

				if (verdict == BotModules.BotOrderVerdict.Refuse)
					continue;

				var earlier = gate.NoteIssued(m.Unit, plan.Issuer, world.WorldTick, ri.CrossedOrderWindowTicks, m.Holder);
				if (earlier != null && gate.CrossedPairs[(earlier, plan.Issuer)] == 1)
				{
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI {player.InternalName}: ORDERGATE CROSSED {earlier} then {plan.Issuer} ordered {m.Unit.Info.Name} {m.Unit.ActorID} within {ri.CrossedOrderWindowTicks} ticks (tick {world.WorldTick}; first of this pair)");
#endif
				}
			}

			if (world.WorldTick - gatePruneTick > 500)
			{
				gatePruneTick = world.WorldTick;
				gate.Prune(a => a.IsDead || !a.IsInWorld);
			}
		}

		// BOT-DECISION-LOG-01: anomaly lease_conflict, one record per Conflict, Refuse or Preempt verdict at the order gate.
		// Observation only; no-op when the sink is off.
		void RecordLeaseConflict(BotModules.BotOrderVerdict verdict, string issuer, string holder, long leaseSerial, Actor unit, Order order)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			// Per tick budget, cadence and the dead-unit sweep live in LeaseConflictLimiter (review fix round 2).
			if (!leaseConflicts.TryRecord(world.WorldTick, (long)unit.ActorID, unit, leaseSerial, issuer, verdict, out var count))
				return;
			leaseConflictSeat ??= Array.IndexOf(world.Players, player);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("anomaly", world.WorldTick, "unit_lease")
				.Str("anomaly", "lease_conflict")
				.Str("verdict", verdict.ToString())
				.Int("seat", leaseConflictSeat.Value)
				.Str("issuer", issuer)
				.Str("holder", holder ?? "none")
				.Long("actor_id", unit.ActorID)
				.Str("actor", unit.Info.Name)
				.Str("order", order.OrderString)
				.Int("count", count));
		}

		// BOT-DECISION-LOG-01 (round 3): lease_conflict tallies are reconciled against the live leases on the bot's own clock, so an
		// ended lease is dropped within one SweepTicks period whether or not another conflict arrives. Runs from DrainOrders each tick.
		void ReconcileLeaseConflicts()
		{
			if (leaseConflicts.Tracked == 0 || decisionHub?.Decisions.Enabled != true)
				return;

			var leases = BotUnitLeases.Of(player);
			leaseConflicts.Reconcile(world.WorldTick, u => u.IsDead || !u.IsInWorld || leases == null ? null : leases.LeaseOf(u)?.Serial);
		}

		// Actor-authored combat unloading is a local transport ability, not a squad hand-off.
		// Only the existing external trigger manager may use this exception; movement and
		// other modules' orders still require the normal lease verdict.
		internal static bool IsTransportSelfUnload(string issuer, string order, bool hasCargo) =>
			hasCargo && order == "Unload" && BotIssuer.TypeOf(issuer) == "ExternalBotOrdersManager";

		void ITick.Tick(Actor self)
		{
			if (!IsEnabled || self.World.IsLoadingGameSave)
				return;

			// first, so that a unit coming into view is judged fresh by this tick's modules
			NoteDisguisesInSight();

			// BDL-HARDEN-03: the series scan advances one bounded slice per game tick, so the state dump never scans the whole world.
			if (moduleLogOn)
				StepSeriesScan();

#if CAMEO_DEV_LOGGING
			var tickGcStart = GcStamp.Now();
			var tickStart = OpenRA.Mods.CA.DevCheckClock.Now();
			if (SquadShadowQueueCount.FirstReadyTick == null &&
				!string.Equals(player.BotType, "classic", StringComparison.OrdinalIgnoreCase))
				SquadShadowQueueCount.NoteReady(
					BotUnitLeases.Of(player) is BotModules.BotUnitLeaseRegistry { SquadShadowReady: true }, world.WorldTick);

			tickModuleTicks = 0;
			tickModuleCalls.Clear();
			defendReactions?.Expire(world.WorldTick);
			if (defendReactions != null && world.WorldTick % DefendReactionTracker.NearBaseProbeTicks == 0)
				ProbeEnemyNearBase();
#endif

			DrainTransportEvictions();

			// QW-B: the family roster is built at the first bot tick, once every bot has activated.
			if (info.SlotPhasedTimers)
				BotSlotPhase.Prepare(world);

			if (seat != null && seat.Gated)
			{
				// STAGGER_DESIGN_06 6.1: BeginVisit -> drain FIFO -> modules -> EndVisit. The order drain below stays every tick (D-1).
				if (scheduler.Core.BeginVisit(seat, world.WorldTick))
				{
					using (new PerfSample("bot_tick"))
					{
						while (scheduler.Core.TryDequeue(seat, out var queued))
							Deliver(queued);

						scheduler.Core.BeginRunning(seat);
						RunModules();
					}

					scheduler.Core.EndVisit(seat);
				}
			}
			else
			{
				using (new PerfSample("bot_tick"))
					RunModules();
			}

#if CAMEO_DEV_LOGGING
			if (info.ModulePerfReportIntervalTicks > 0 && ++ticksSinceReport >= info.ModulePerfReportIntervalTicks)
			{
				ticksSinceReport = 0;
				ReportModuleTiming(false);
			}

			var drainStart = OpenRA.Mods.CA.DevCheckClock.Now();
			DrainOrders();
			var tickEnd = OpenRA.Mods.CA.DevCheckClock.Now();
			ReportTickSpike(tickEnd - tickStart, tickEnd - drainStart, tickGcStart);
#else
			DrainOrders();
#endif
		}

		// Output metering: every tick, gated or not (D-1).
		void DrainOrders()
		{
			if (parts == null)
			{
				DrainQueueCore();
				return;
			}

			if (drainingOrders)
				return;

			drainingOrders = true;
			try
			{
				DrainQueueCore();
			}
			finally
			{
				drainingOrders = false;
			}
		}

		void DrainQueueCore()
		{
			// RunModules has returned, including any issuer loop that queued a stand-down order.
			DrainTransportEvictions();
			DispatchQueuedOrders();
			// Deferral can evict a second order while reinserting the detached head.
			DrainTransportEvictions();
		}

		void DispatchQueuedOrders()
		{
			ReconcileLeaseConflicts();
			#if CAMEO_DEV_LOGGING
			// R5: one dispatch_latency row per issuer per 250-tick window, logged when the window index changes.
			var latencyWindow = world.WorldTick / 250;
			if (latencyWindow != dispatchWindow)
			{
				if (dispatchWindow >= 0)
				{
					dispatchLatency.Close(dispatchRows);
					foreach (var row in dispatchRows)
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI {player.InternalName}: dispatch_latency window_end={world.WorldTick} issuer={row.Issuer} n={row.Count} max={row.Max} p95={row.P95} window=250");
					dispatchRows.Clear();
				}

				dispatchWindow = latencyWindow;
			}
#endif

			// Ceiling of count / quotient without the (count + quotient - 1) sum, which can overflow.
			var quotient = info.MinOrderQuotientPerTick;
			var ordersToIssueThisTick = Math.Min(orders.Count / quotient + (orders.Count % quotient == 0 ? 0 : 1), orders.Count);
			for (var i = 0; i < ordersToIssueThisTick && orders.Count > 0; i++)
			{
				var node = orders.First;
				var item = node.Value;
				var part = parts?.Detach(node);
#if CAMEO_DEV_LOGGING
				var joinRecorder = decisionHub?.Join;
				var serial = joinRecorder?.Take(node) ?? 0;
#endif
				orders.RemoveFirst();

				// AR-8: the gate runs here, when the order would act — a refused order costs no action.
				// UBA-CORE-01b: evaluate (pure) -> budget -> revalidate -> commit lease change -> dispatch -> record.
#if CAMEO_DEV_LOGGING
				using var dispatchTrace = new DispatchTrace(this, joinRecorder, serial, node);
#endif
				BotModules.BotDispatchResult result;
				try
				{
					inFlightPart = part;
					var stale = part != null && !parts.Matches(part, world.WorldTick);
					result = stale ? BotModules.BotDispatchResult.Refused : GateAndDispatch(item);
#if CAMEO_DEV_LOGGING
					if (stale)
						joinRecorder?.End(player, serial, "refused", item.Order, item.Issuer);
#endif
					if (part != null && result != BotModules.BotDispatchResult.Deferred)
					{
						var end = result switch
						{
							BotModules.BotDispatchResult.Issued => PartEnd.Issued,
							BotModules.BotDispatchResult.CommitFailed => PartEnd.CommitFailed,
							_ => stale ? PartEnd.Stale : PartEnd.Refused
						};

						parts.Close(part, end, world.WorldTick);
					}
				}
				catch
				{
#if CAMEO_DEV_LOGGING
					squadShadowSamples?.Complete(node, "dispatch_unknown");
#endif
					if (part != null && !part.Closed)
						parts.Close(part, part.Returned ? PartEnd.Issued :
							part.Entered ? PartEnd.DispatchUnknown : PartEnd.Aborted, world.WorldTick);
					throw;
				}
				finally
				{
					inFlightPart = null;
				}

#if CAMEO_DEV_LOGGING
				if (result == BotModules.BotDispatchResult.CommitFailed)
					joinRecorder?.End(player, serial, "commit_failed", item.Order, item.Issuer);
#endif
				switch (result)
				{
					case BotModules.BotDispatchResult.CommitFailed:
					case BotModules.BotDispatchResult.Refused:
#if CAMEO_DEV_LOGGING
						squadShadowSamples?.Complete(node, result == BotModules.BotDispatchResult.Refused ? "refused" : "commit_failed");
#endif
						// Tracked orders are never grouped, so a null gate result means the
						// exact registered instance died here — terminal RefusedLocally.
						NotifyDisposition(true, item.Order, BotOrderOutcome.RefusedLocally);
						continue;

					case BotModules.BotDispatchResult.Deferred:
						// The budget, not the gate, stopped it: it goes back to the front for next tick
						// instead of vanishing the way a dequeued-then-abandoned order used to. Nothing was
						// changed: no lease, no counter, no log line (a deferred order leaves no trace).
						try
						{
							// Deferral normally has no callbacks. Keep the detached head if a hook refilled the queue.
							while (part != null && orders.Count >= info.MaxQueuedOrders)
							{
								var displaced = orders.First;
								var evicted = parts.Detach(displaced);
#if CAMEO_DEV_LOGGING
								squadShadowSamples?.Complete(displaced, "evicted");
								joinRecorder?.End(player, joinRecorder.Take(displaced), "evicted", displaced.Value.Order, displaced.Value.Issuer);
#endif
								orders.RemoveFirst();
								DroppedOrders++;
								parts.Close(evicted, PartEnd.Evicted, world.WorldTick);
								RecordTransportEviction(displaced.Value.Order, displaced.Value.Issuer, displaced.Value.Stamps);
								NotifyDisposition(true, displaced.Value.Order, BotOrderOutcome.RefusedLocally);
							}

							if (part == null)
								orders.AddFirst(item);
							else
								orders.AddFirst(node);
							if (part != null)
								parts.Requeue(part);
#if CAMEO_DEV_LOGGING
							squadShadowSamples?.Rebind(node, orders.First);
							joinRecorder?.Retry(orders.First, serial);
#endif
							NotifyDisposition(false, item.Order, BotOrderOutcome.Deferred);
						}
						catch
						{
							if (part != null && !part.Closed)
							{
								if (node.List == orders)
									orders.Remove(node);
								parts.Close(part, PartEnd.Aborted, world.WorldTick);
							}

							throw;
						}
						return;
				}

				// Routing released it — terminal for tracking. NOT engine acceptance,
				// queue insertion or production completion (Sol 0CB8EF18 §1).
				NotifyDisposition(true, item.Order, BotOrderOutcome.IssuedToWorld);
#if CAMEO_DEV_LOGGING
				dispatchLatency.Observe(item.Issuer, world.WorldTick - item.EnqueuedTick);
#endif
			}
		}

		// STAGGER-ENG-01 (Opus ruling): the engine-owned IBotTick modules with call-counted timers (ENGINE_REPLAY_LIST_01).
		// Matched by type name; every one lives in engine/ (OpenRA.Mods.Common / OpenRA.Mods.AS).
		public static readonly HashSet<string> EngineReplay = new()
		{
			"PowerDownBotModule", "SupportPowerBotASModule", "SendUnitToAttackBotModule", "LoadCargoBotModule",
			"McvExpansionManagerBotModule", "MinelayerBotModule", "ResourceMapBotModule",
		};

		// The module loop. A gated bot calls it once per visit; every other bot, every tick.
		void RunModules()
		{
			// PERF-PREREQ-SCAN-01: one owned-prerequisite scan for the whole visit of this bot (TechTree.BeginVisit). The modules only read the world
			// here and issue orders, which act in a later tick; an actor change inside the visit drops the answer in the engine all the same.
			var prerequisites = player?.PlayerActor.TraitOrDefault<TechTree>();
			prerequisites?.BeginVisit();
			try
			{
				RunModuleLoop();
			}
			finally
			{
				prerequisites?.EndVisit();
			}
		}

		void RunModuleLoop()
		{
			// Every module ticks every tick — timers (scan intervals, countdowns)
			// live inside BotTick, so an attention budget must not skip whole
			// modules here. Attention gating needs a clock/decision split first.
			Sync.RunUnsynced(Game.Settings.Debug.SyncCheckBotModuleCode, world, () =>
			{
				for (var m = 0; m < tickModules.Length; m++)
				{
					var t = tickModules[m];
					if (!t.IsTraitEnabled())
						continue;

					issuer = issuerOf.TryGetValue(t, out var n) ? n : t.GetType().Name;
					BotOrderSource.Reset(); // P4: DEV only (Conditional); every module call starts with no order-source scope open.

					// STAGGER-ENG-01: an engine-owned module counts BotTick calls and cannot be edited here, so the
					// gated visit replays its call once per elapsed tick. At N = 1 (and for every ungated bot) Elapsed
					// is 1, so it runs exactly once, as before.
					var calls = IsGated && EngineReplay.Contains(t.GetType().Name) ? Math.Max(1, Clock.Elapsed) : 1;
#if CAMEO_DEV_LOGGING
					for (var i = 0; i < calls; i++)
					{
						using var smartVisit = t is SquadManagerBotModuleCA or UnitBuilderBotModuleCA or BotModules.EngineerBotModule or BotModules.MasterAiBotModule
								or SupportPowerSliceBotModule
							? SmartCost.Visit(player, issuer) : default;
						var gcStart = GcStamp.Now();
						var allocThreadStart = GC.GetAllocatedBytesForCurrentThread();
						var allocProcStart = GC.GetTotalAllocatedBytes(false);
						var started = OpenRA.Mods.CA.DevCheckClock.Now();
						t.BotTick(this);
						var took = OpenRA.Mods.CA.DevCheckClock.Now() - started;
						SmartCost.Stop();
						var allocThread = GC.GetAllocatedBytesForCurrentThread() - allocThreadStart;
						var allocProc = GC.GetTotalAllocatedBytes(false) - allocProcStart;
						RecordModuleCall(t, took, gcStart, allocThread, allocProc);
						if (moduleLogOn)
						{
							RecordModuleLog(m, took);
							RecordSlowCall(t, took, gcStart, world.WorldTick);
						}
						if (t is BotModules.ExpansionPlannerBotModule &&
							world.WorldActor.TraitOrDefault<CameoLogHub>()?.Flight is { FlightEnabled: true } flight)
							flight.FlightExpansionService(Array.IndexOf(world.Players, player), world.WorldTick);
					}
#else
					for (var i = 0; i < calls; i++)
					{
						// BDL-ALL-01: the module's time is measured only while the decision log runs.
						if (moduleLogOn)
						{
							var started = System.Diagnostics.Stopwatch.GetTimestamp();
							t.BotTick(this);
							RecordModuleLog(m, System.Diagnostics.Stopwatch.GetTimestamp() - started);
						}
						else
							t.BotTick(this);
					}
#endif

#if CAMEO_DEV_LOGGING
					if (BotOrderSource.Depth != 0)
						if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
							Log.Write("debug", $"AI {player.InternalName}: ORDERSOURCE depth {BotOrderSource.Depth} after {issuer} (tick {world.WorldTick})");
#endif
					issuer = null;
				}
			});
		}

#if CAMEO_DEV_LOGGING
		static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

		string ModuleLabel(IBotTick t) => issuerOf.TryGetValue(t, out var n) ? n : t.GetType().Name;

		void RecordModuleCall(IBotTick t, long ticks, GcStamp gcStart, long allocThread, long allocProc)
		{
			// PERF-WARMUP-01: read once, first thing after the call, and kept for the slow row of the same call (RecordSlowCall), so neither row
			// counts the recorders' own first-run compiles.
			lastCallJit = gcStart.DeltaJit();
			lastPauseUs = gcStart.PauseUs;
			lastTech = gcStart.TechDelta();
			var over10 = ticks * 1000 >= 10 * Stopwatch.Frequency ? 1 : 0;
			var over5 = ticks * 1000 >= 5 * Stopwatch.Frequency;

			// 2c: the game-over ticks (world.IsGameOver) are a bucket of their own: the post-game cleanup must not read as play-time cost.
			// The first 10 world ticks are a start spike (PERF RULE) and stay out of the after-10 count.
			var over = world.IsGameOver;
			var after10 = !over && world.WorldTick > 10;
			Bump(moduleWindow, t, ticks, over10, over5, after10, allocThread, allocProc, over);
			Bump(moduleTotal, t, ticks, over10, over5, after10, allocThread, allocProc, over);
			if (!over && moduleTotal.TryGetValue(t, out var jitStat))
			{
				jitStat.TechScans += lastTech.Count;
				jitStat.TechBytes += lastTech.Bytes;
				jitStat.JitTicks += lastCallJit.Ticks;
				jitStat.JitMethods += lastCallJit.Methods;
				if (over5 && after10)
					jitStat.JitTicksOver5After10 += lastCallJit.Ticks;
				if (after10)
				{
					jitStat.JitTicksAfter10 += lastCallJit.Ticks;
					jitStat.JitMethodsAfter10 += lastCallJit.Methods;
				}
			}

			// SPIKE-FRANS-01: every AI shares one client index and prints the same player name, so the seat is its internal name and actor id.
			tickModuleTicks += ticks;
			var label = ModuleLabel(t);
			tickModuleCalls.Add((label, ticks));
			if (info.ModuleSpikeLogMs > 0 && ticks * 1000 >= info.ModuleSpikeLogMs * Stopwatch.Frequency)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", string.Format(System.Globalization.CultureInfo.InvariantCulture,
						"[BOT-MODULE-SPIKE][WT {0}] seat={1}#{2} module={3} = {4:F1} ms {5} jit[methods={6} ms={7:F1}]",
						world.WorldTick, player.InternalName, player.PlayerActor.ActorID, label, Ms(ticks), gcStart.Since(),
						lastCallJit.Methods, TimeSpan.FromTicks(lastCallJit.Ticks).TotalMilliseconds));
		}

		// One line when a whole bot tick (visit) is slow: the modules' share, the order drain, and the remainder (queue delivery, slot phase,
		// probes) that the per-module timers never saw, with the three costliest module calls and the GC delta.
		void ReportTickSpike(long totalTicks, long drainTicks, GcStamp gcStart)
		{
			// 2c (d): the overhead no module timer sees. Accumulated for every bot tick (not only spikes).
			var overhead = Math.Max(0, totalTicks - tickModuleTicks - drainTicks);
			if (world.IsGameOver)
			{
				overheadGoTicks += overhead;
				overheadGoWindowTicks += overhead;
			}
			else
			{
				overheadWindowTicks += overhead;
				overheadWindowVisits++;
				overheadTotalTicks += overhead;
				overheadTotalVisits++;
				if (overhead > overheadWindowMaxTicks)
					overheadWindowMaxTicks = overhead;
				if (overhead > overheadTotalMaxTicks)
					overheadTotalMaxTicks = overhead;
			}

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world) && info.ModuleSpikeLogMs > 0 && totalTicks * 1000 >= info.ModuleSpikeLogMs * Stopwatch.Frequency)
			{
				var worst = string.Join(", ", tickModuleCalls.OrderByDescending(c => c.Ticks).Take(3)
					.Select(c => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}={1:F1}ms", c.Name, Ms(c.Ticks))));
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", string.Format(System.Globalization.CultureInfo.InvariantCulture,
						"[BOT-TICK-SPIKE][WT {0}] seat={1}#{2} mode={3} total={4:F1} ms modules={5:F1} drain={6:F1} other={7:F1} worst: {8} {9}",
						world.WorldTick, player.InternalName, player.PlayerActor.ActorID, seat == null ? "ungated" : seat.Gated ? "gated" : "n1",
						Ms(totalTicks), Ms(tickModuleTicks), Ms(drainTicks), Ms(totalTicks - tickModuleTicks - drainTicks), worst, gcStart.Since()));
			}

			tickModuleTicks = 0;
			tickModuleCalls.Clear();
		}

		static void Bump(Dictionary<IBotTick, ModuleStat> map, IBotTick t, long ticks, int over10, bool over5, bool after10,
			long allocThread, long allocProc, bool gameOver)
		{
			if (!map.TryGetValue(t, out var s))
				map[t] = s = new ModuleStat();

			// Game-over calls (world.IsGameOver) go ONLY to the go_* bucket: total_ms, calls, max_ms, ge10ms, ge5ms, ge5ms_after10 and alloc_* are play time alone.
			if (gameOver)
			{
				s.GoCalls++;
				s.GoTicks += ticks;
				s.GoAllocBytes += allocThread;
				return;
			}

			s.Ticks += ticks;
			s.Calls++;
			s.Over10Ms += over10;
			if (ticks > s.MaxTicks)
				s.MaxTicks = ticks;

			if (over5)
				s.Over5Ms++;
			if (over5 && after10)
				s.Over5MsAfter10++;

			s.AllocBytes += allocThread;
			s.AllocProcBytes += allocProc;
			if (allocThread > s.AllocMaxBytes)
				s.AllocMaxBytes = allocThread;
		}

		static double Kb(long bytes) => bytes / 1024.0;

		// Into the existing perf log (Logs/perf.log) and, for the window line, the debug log. DEV builds only.
		// Window (every ModulePerfReportIntervalTicks): one line with the top ModulePerfReportTop modules.
		// Game end (final = true): one line per module over the whole game.
		void ReportModuleTiming(bool final)
		{
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			var map = final ? moduleTotal : moduleWindow;
			if (map.Count == 0)
				return;

			var rows = map
				.Select(kv => (Name: ModuleLabel(kv.Key), Stat: kv.Value))
				.OrderByDescending(m => m.Stat.Ticks)
				.ToList();

			var tick = world.WorldTick;
			var seatNote = seat == null ? "ungated" : seat.Gated ? "gated" : "n1";
			// seat = the internal name: player= is the client index, shared by every AI of one host (SPIKE-FRANS-01).
			var head = string.Format(System.Globalization.CultureInfo.InvariantCulture, "BotModuleTiming player={0} tick={1} mode={2} seat={3}",
				player.ClientIndex, tick, seatNote, player.InternalName);

			if (final)
			{
				foreach (var m in rows)
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("perf", string.Format(System.Globalization.CultureInfo.InvariantCulture,
							"{0} scope=game module={1} total_ms={2:F1} calls={3} max_ms={4:F2} ge10ms={5}"
							+ " ge5ms={6} ge5ms_after10={7} alloc_kb={8:F0} alloc_max_kb={9:F0} alloc_proc_kb={10:F0} go_calls={11} go_ms={12:F1} go_alloc_kb={13:F0}"
							+ " jit_ms={14:F1} jit_methods={15} jit_ms_ge5_after10={16:F1}"
							+ " jit_ms_after10={17:F1} jit_methods_after10={18}"
							+ " tech_scans={19} tech_scan_b={20}",
							head, m.Name, Ms(m.Stat.Ticks), m.Stat.Calls, Ms(m.Stat.MaxTicks), m.Stat.Over10Ms,
							m.Stat.Over5Ms, m.Stat.Over5MsAfter10, Kb(m.Stat.AllocBytes), Kb(m.Stat.AllocMaxBytes), Kb(m.Stat.AllocProcBytes),
							m.Stat.GoCalls, Ms(m.Stat.GoTicks), Kb(m.Stat.GoAllocBytes),
							TimeSpan.FromTicks(m.Stat.JitTicks).TotalMilliseconds, m.Stat.JitMethods, TimeSpan.FromTicks(m.Stat.JitTicksOver5After10).TotalMilliseconds,
							TimeSpan.FromTicks(m.Stat.JitTicksAfter10).TotalMilliseconds, m.Stat.JitMethodsAfter10, m.Stat.TechScans, m.Stat.TechBytes));

				// One row for the time no module timer sees (2c d): whole bot tick - modules - order drain.
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("perf", string.Format(System.Globalization.CultureInfo.InvariantCulture,
						"{0} scope=game module=ModularBot.overhead total_ms={1:F1} calls={2} max_ms={3:F2} go_ms={4:F1}",
						head, Ms(overheadTotalTicks), overheadTotalVisits, Ms(overheadTotalMaxTicks), Ms(overheadGoTicks)));
			}
			else
			{
				var top = string.Join(", ", rows.Take(info.ModulePerfReportTop).Select(m => string.Format(
					System.Globalization.CultureInfo.InvariantCulture, "{0}={1:F1}ms/{2}c/max{3:F2}/ge10:{4}/ge5:{5}/ge5a10:{6}/akb:{7:F0}/akmax:{8:F0}/go:{9}c,{10:F0}kb",
					m.Name, Ms(m.Stat.Ticks), m.Stat.Calls, Ms(m.Stat.MaxTicks), m.Stat.Over10Ms,
					m.Stat.Over5Ms, m.Stat.Over5MsAfter10, Kb(m.Stat.AllocBytes), Kb(m.Stat.AllocMaxBytes), m.Stat.GoCalls, Kb(m.Stat.GoAllocBytes))));
				var line = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} scope=window total_ms={1:F1} calls={2} top: {3}",
					head, rows.Sum(m => Ms(m.Stat.Ticks)), rows.Sum(m => m.Stat.Calls), top);
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("perf", line);
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", line);

				// 2c (d): the overhead of the window as its own row, so the top list and its format stay as they were.
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("perf", string.Format(System.Globalization.CultureInfo.InvariantCulture,
						"{0} scope=window_overhead overhead_ms={1:F1} ticks={2} max_ms={3:F2} go_ms={4:F1}",
						head, Ms(overheadWindowTicks), overheadWindowVisits, Ms(overheadWindowMaxTicks), Ms(overheadGoWindowTicks)));
				overheadGoWindowTicks = 0;
				overheadWindowTicks = 0;
				overheadWindowVisits = 0;
				overheadWindowMaxTicks = 0;
				moduleWindow.Clear();
			}
		}

		/// <summary>Game end: the scheduler (a world trait, so it receives IGameOver) flushes every registered bot.</summary>
		public void FlushModuleTiming()
		{
			ReportModuleTiming(true);
			WriteSlowCap(world.WorldTick);
		}

		// DEV only (F-B enemy_near_base): every NearBaseProbeTicks, the lowest-id visible armed enemy unit within NearBaseCells of the
		// base anchor (this player's lowest-id BaseProvider building, the construction yard) opens a trigger. Read only: no RNG, no
		// order, an id-minimum pick so the result does not depend on enumeration order. Ungated: runs every tick of the bot, not
		// only on its visit.
		void ProbeEnemyNearBase()
		{
			Actor anchor = null;
			foreach (var a in world.ActorsHavingTrait<BaseProvider>())
				if (a.Owner == player && a.IsInWorld && !a.IsDead && (anchor == null || a.ActorID < anchor.ActorID))
					anchor = a;

			if (anchor == null)
				return;

			Actor intruder = null;
			foreach (var e in world.FindActorsInCircle(anchor.CenterPosition, WDist.FromCells(DefendReactionTracker.NearBaseCells)))
			{
				if (!e.IsInWorld || e.IsDead || e.Owner == null || e.Owner.NonCombatant || player.RelationshipWith(e.Owner) != PlayerRelationship.Enemy)
					continue;

				if (!e.Info.HasTraitInfo<AttackBaseInfo>() || e.Info.HasTraitInfo<BuildingInfo>() || !e.CanBeViewedByPlayer(player))
					continue;

				if (intruder == null || e.ActorID < intruder.ActorID)
					intruder = e;
			}

			if (intruder != null)
				defendReactions.Trigger(world.WorldTick, DefendReactionTracker.EnemyNearBase, intruder.ActorID, intruder.Location.X, intruder.Location.Y);
		}

		/// <summary>Game end: still-open defend triggers are written as censored (not none), see DefendReactionTracker.Flush.
		/// Called from the scheduler's GameOver, so only registered (round-robin family) bots flush; a classic bot's open triggers are
		/// not written. Accepted (Opus): the evaluation uses family bots only.</summary>
		public void FlushDefendReactions() => defendReactions?.Flush(world.WorldTick);

		/// <summary>Game end (ENG-FOG-COMPETENCE-01): every module that reports at game over flushes, without needing another bot visit. Idempotent per module.</summary>
		public void FlushGameOverModules()
		{
			splashHits?.Flush(world.WorldTick);
			foreach (var m in player.PlayerActor.TraitsImplementing<BotModules.IBotGameOverFlush>())
				m.FlushGameOver();
		}
#endif

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (!IsEnabled || self.World.IsLoadingGameSave)
				return;

#if CAMEO_DEV_LOGGING
			if (defendReactions != null && e.Damage != null && e.Damage.Value > 0 && e.Attacker != null && !e.Attacker.Disposed
				&& e.Attacker.Owner != null && !e.Attacker.Owner.NonCombatant
				&& player.RelationshipWith(e.Attacker.Owner) == PlayerRelationship.Enemy)
				defendReactions.Trigger(world.WorldTick,
					self.Info.HasTraitInfo<BuildingInfo>() ? DefendReactionTracker.BuildingAttacked
					: self.Info.HasTraitInfo<HarvesterInfo>() ? DefendReactionTracker.HarvesterAttacked
					: DefendReactionTracker.UnitAttacked,
					self.ActorID, self.Location.X, self.Location.Y);

			NoteSplashHit(self, e);
#endif

			if (seat == null || !seat.Gated)
			{
				DeliverAttack(self, e, false, world.WorldTick);
				return;
			}

			// A module that reads live state in its response (EngagementLog: liveness, health, location) takes an event-time
			// snapshot and gets its own event; the queued attack below skips it (DeliverAttack, gatedPath).
			foreach (var t in attackResponseModules)
			{
				if (t is not IBotAttackSnapshotter snapshotter || !t.IsTraitEnabled())
					continue;

				var snapshot = snapshotter.SnapshotAttack(self, e);
				if (snapshot == null)
					continue;

				snapshot.Recipient = KeyOf(t);
				if (!TryDefer(() => snapshot) && t is IBotEventReceiver receiver)
					receiver.ReceiveBotEvent(snapshot);
			}

			// 6.3: a gated bot's attack response is queued to its slot and delivered through the same body.
			if (!TryDefer(() => AttackEvent.From(self, e)))
				DeliverAttack(self, e, true, world.WorldTick);
		}

		// 6.3: today's Damaged body. The context is identical: PerfSample, the unsynced wrapper and flag, emergency = true,
		// the issuer per module, and the module order. The gated path restores the previous issuer and flag instead of
		// resetting them, so a nested delivery inside a running module does not clobber that module's issuer.
		void DeliverAttack(Actor self, AttackInfo e, bool gatedPath, int hitTick)
		{
			using (new PerfSample("bot_attack_response"))
			{
				Sync.RunUnsynced(Game.Settings.Debug.SyncCheckBotModuleCode, world, () =>
				{
					// M3-b K1: the danger feed writer is the first statement of the unsynced block, before any module runs.
					RecordDangerEvent(self, e);
					var previousIssuer = issuer;
					var previousEmergency = emergency;
					emergency = true;
					foreach (var t in attackResponseModules)
					{
						if (!t.IsTraitEnabled())
							continue;

						// Snapshotters were handed their own event-time snapshot by Damaged.
						if (gatedPath && t is IBotAttackSnapshotter)
							continue;

						issuer = issuerOf.TryGetValue(t, out var n) ? n : t.GetType().Name;
						var previousHit = BotHitContextCA.Current;
						try
						{
							BotHitContextCA.Current = new BotHitContextCA.Snapshot(hitTick, self.ActorID);
							t.RespondToAttack(this, self, e);
						}
						finally
						{
							BotHitContextCA.Current = previousHit;
						}
					}

					if (gatedPath)
					{
						issuer = previousIssuer;
						emergency = previousEmergency;
					}
					else
					{
						issuer = null;
						emergency = false;
					}
				});
			}
		}

		/// <summary>HOTFIX-RR-01 B: the AttackInfo a queued attack notice is delivered with, or null to drop it. Dropped while the
		/// damaged actor is gone (null, destroyed or out of the world): the immediate (ungated) path runs inside Damaged, where it
		/// always exists, but a queued notice can outlive it (RR-on smoke: HarvesterBotModuleCA.RespondToAttack read a trait of a
		/// destroyed ore truck). A destroyed attacker becomes null on a COPY (the original AttackInfo is shared with other
		/// listeners); every RespondToAttack null-checks the attacker before its first read.</summary>
		public static AttackInfo QueuedAttackInfo(Actor self, AttackInfo e)
		{
			if (self == null || e == null || self.Disposed || !self.IsInWorld)
				return null;

			if (e.Attacker == null || !e.Attacker.Disposed)
				return e;

			return new AttackInfo
			{
				Attacker = null,
				Damage = e.Damage,
				DamageState = e.DamageState,
				PreviousDamageState = e.PreviousDamageState,
				ProjectileType = e.ProjectileType,
			};
		}

		// Delivery of a queued event at this bot's visit. An empty recipient module means the bot itself.
		void Deliver(BotEvent ev)
		{
			if (ev.Recipient.Module.Length == 0)
			{
				if (ev is AttackEvent a)
				{
					// HOTFIX-RR-01 B: like A-1 below, the damaged actor may have been destroyed (or left the world) while the
					// notice waited for the slot; the attack modules read its traits, so such a notice is dropped without a call.
					// A destroyed attacker is delivered as null (all 18 RespondToAttack implementations null-check it first).
					var info = QueuedAttackInfo(a.Self, a.Info);
					if (info != null)
						DeliverAttack(a.Self, info, true, a.ArrivalTick);
				}
				else if (ev is OrderDispositionEvent disposition)
				{
					if (disposition.Order != null)
						DeliverDisposition(disposition.Order, (BotOrderOutcome)disposition.Outcome, disposition.Terminal);
					else
						DispositionUnmatched++;
				}
				else if (ev is LeaseLostEvent lost)
				{
					// A-1: the unit may have died while the notice waited for the slot. A dead or unresolvable unit is
					// dropped without a call, which is what every holder does with it anyway.
					var unit = lost.Unit ?? world.GetActorById(lost.UnitActorId);
					if (unit != null && !unit.IsDead)
						BotModules.BotUnitLeaseRegistry.NotifyLeaseLost(player, unit, lost.PreviousHolder, lost.NewOwner, (BotLeasePurpose)lost.Purpose);
				}

				return;
			}

			if (receivers.TryGetValue(ev.Recipient.Module, out var receiver))
				receiver.ReceiveBotEvent(ev);
		}

	}
}
