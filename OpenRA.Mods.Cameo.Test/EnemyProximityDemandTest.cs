#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-AURA-02 (Orchestrator ruling 12-10): the EnemyProximity aura (PhysicalStateAura@EnemyProximity on every unit and defence) feeds only five
	// RA2 upgrade templates. It now runs only while some player owns one of those upgrades. These tests cover (1) the demand bookkeeping and the
	// world trait that tells the per-actor gates (behaviour, no engine types), and (2) source pins for the yaml wiring: the aura is gated, the
	// watcher lists exactly the unlocks of the consumer templates, and no other yaml reads the state.
	[TestFixture]
	public sealed class EnemyProximityDemandTest
	{
		const string Tesla = "ra2_soviets_doctrine_tesladischargearmor";
		const string IonPulse = "ra2_allies_upgrade_ionpulseplating";
		const string Prismatic = "ra2_allies_upgrade_prismaticbarrier";
		const string ChaosGas = "yuri_doctrine_chaosgasemitters";
		const string PsionicShields = "yuri_doctrine_psionicvehicleshields";

		sealed class Listener : IEnemyProximityDemandListener
		{
			public readonly List<bool> Calls = [];
			public readonly string Name;
			readonly List<string> log;

			public Listener(string name = null, List<string> log = null)
			{
				Name = name;
				this.log = log;
			}

			public void DemandChanged(bool demanded)
			{
				Calls.Add(demanded);
				log?.Add(Name);
			}
		}

		// ---- 1. bookkeeping ----------------------------------------------------------------------------------------------------------

		[Test]
		public void NothingIsDemandedUntilAnUpgradeIsOwned()
		{
			var core = new EnemyProximityDemandCore();
			Assert.That(core.Demanded, Is.False);
			Assert.That(core.ActiveCount, Is.EqualTo(0));
		}

		[Test]
		public void TheFirstUpgradeTurnsDemandOnAndTheLastOneOffAgain()
		{
			var core = new EnemyProximityDemandCore();
			Assert.That(core.Set(1, Tesla, true), Is.True, "0 -> 1 flips");
			Assert.That(core.Set(1, IonPulse, true), Is.False, "1 -> 2 does not flip");
			Assert.That(core.Demanded, Is.True);
			Assert.That(core.Set(1, Tesla, false), Is.False, "2 -> 1 does not flip");
			Assert.That(core.Demanded, Is.True);
			Assert.That(core.Set(1, IonPulse, false), Is.True, "1 -> 0 flips");
			Assert.That(core.Demanded, Is.False);
		}

		[Test]
		public void ReAnnouncingAnUnchangedStateChangesNothing()
		{
			var core = new EnemyProximityDemandCore();
			Assert.That(core.Set(1, Tesla, false), Is.False, "the tech tree reports 'unavailable' once at its first update");
			Assert.That(core.Set(1, Tesla, true), Is.True);
			Assert.That(core.Set(1, Tesla, true), Is.False);
			Assert.That(core.ActiveCount, Is.EqualTo(1));
			Assert.That(core.Set(1, Tesla, false), Is.True);
			Assert.That(core.Set(1, Tesla, false), Is.False);
			Assert.That(core.ActiveCount, Is.EqualTo(0));
		}

		[Test]
		public void TwoPlayersWithTheSameUpgradeAreTwoPairs()
		{
			var core = new EnemyProximityDemandCore();
			core.Set(1, Tesla, true);
			core.Set(2, Tesla, true);
			Assert.That(core.ActiveCount, Is.EqualTo(2));

			// One player losing it (defeated, upgrade actor gone) keeps the demand for the other.
			Assert.That(core.Set(1, Tesla, false), Is.False);
			Assert.That(core.Demanded, Is.True);
			Assert.That(core.Set(2, Tesla, false), Is.True);
			Assert.That(core.Demanded, Is.False);
		}

		// ---- 2. the world trait and its listeners -------------------------------------------------------------------------------------

		[Test]
		public void ARegisteringListenerIsToldTheCurrentStateAtOnce()
		{
			var demand = new EnemyProximityDemand();
			var early = new Listener();
			demand.Register(early);
			Assert.That(early.Calls, Is.EqualTo(new[] { false }), "demand 0: the aura stays off");

			demand.SetUpgrade(1, Tesla, true);
			var late = new Listener();
			demand.Register(late);
			Assert.That(late.Calls, Is.EqualTo(new[] { true }), "a unit created while an upgrade is owned starts with the aura on");
		}

		[Test]
		public void DemandTurningOnMidGameSwitchesEveryRegisteredListenerOnceAndOffAgainOnce()
		{
			var demand = new EnemyProximityDemand();
			var listeners = Enumerable.Range(0, 5).Select(_ => new Listener()).ToArray();
			foreach (var l in listeners)
				demand.Register(l);

			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(2, ChaosGas, true);
			demand.SetUpgrade(1, Tesla, true);
			Assert.That(demand.Demanded, Is.True);
			demand.SetUpgrade(1, Tesla, false);
			Assert.That(demand.Demanded, Is.True, "player 2 still owns an upgrade");
			demand.SetUpgrade(2, ChaosGas, false);
			Assert.That(demand.Demanded, Is.False);

			foreach (var l in listeners)
				Assert.That(l.Calls, Is.EqualTo(new[] { false, true, false }), "registration, one flip on, one flip off");
		}

		[Test]
		public void NoListenerIsToldWhileDemandStaysAtZero()
		{
			var demand = new EnemyProximityDemand();
			var l = new Listener();
			demand.Register(l);
			foreach (var key in new[] { Tesla, IonPulse, Prismatic, ChaosGas, PsionicShields })
				demand.SetUpgrade(7, key, false);

			Assert.That(l.Calls, Is.EqualTo(new[] { false }), "the tech tree's first 'unavailable' reports never wake the aura");
		}

		[Test]
		public void ListenersAreToldInRegistrationOrder()
		{
			var demand = new EnemyProximityDemand();
			var log = new List<string>();
			foreach (var name in new[] { "a", "b", "c" })
				demand.Register(new Listener(name, log));

			log.Clear();
			demand.SetUpgrade(1, Tesla, true);
			Assert.That(log, Is.EqualTo(new[] { "a", "b", "c" }), "the same grant order on every client");
		}

		[Test]
		public void AnUnregisteredListenerIsNotToldAndARepeatedRegisterIsOneListener()
		{
			var demand = new EnemyProximityDemand();
			var gone = new Listener();
			var stays = new Listener();
			demand.Register(gone);
			demand.Register(gone);
			demand.Register(stays);
			Assert.That(demand.ListenerCount, Is.EqualTo(2));
			Assert.That(gone.Calls.Count, Is.EqualTo(1), "a second Register is ignored, no second state report");

			demand.Unregister(gone);
			demand.Unregister(gone);
			demand.SetUpgrade(1, Tesla, true);
			Assert.That(gone.Calls, Is.EqualTo(new[] { false }));
			Assert.That(stays.Calls, Is.EqualTo(new[] { false, true }));
			Assert.That(demand.ListenerCount, Is.EqualTo(1));
		}

		sealed class Leaver : IEnemyProximityDemandListener
		{
			public EnemyProximityDemand Demand;
			public IEnemyProximityDemandListener Victim;
			public int Calls;

			public void DemandChanged(bool demanded)
			{
				Calls++;
				if (Demand != null && Victim != null)
					Demand.Unregister(Victim);
			}
		}

		[Test]
		public void AListenerThatLeavesDuringANotificationIsNotToldAfterwardsAndNothingThrows()
		{
			var demand = new EnemyProximityDemand();
			var victim = new Listener();
			var leaver = new Leaver { Victim = victim };
			demand.Register(leaver);
			demand.Register(victim);
			leaver.Demand = demand;

			Assert.DoesNotThrow(() => demand.SetUpgrade(1, Tesla, true));
			Assert.That(victim.Calls, Is.EqualTo(new[] { false }), "disposed between the snapshot and its turn: skipped");
			Assert.That(demand.ListenerCount, Is.EqualTo(1));
		}

		// ---- 2b. grant, first active tick, revoke (Orchestrator ruling 3: the three required tests) -------------------------------------

		// One actor's gate as the game wires it: the real toggle behind a listener, with a recording grant/revoke.
		sealed class Gate : IEnemyProximityDemandListener
		{
			public readonly List<string> Events = [];
			public int Active;
			public int MaxActive;
			public readonly DemandConditionToggle Toggle;
			int nextToken = 100;

			public Gate(List<string> shared = null, string name = null)
			{
				Toggle = new DemandConditionToggle(
					() =>
					{
						Events.Add("grant");
						shared?.Add(name + ":grant");
						Active++;
						MaxActive = Math.Max(MaxActive, Active);
						return nextToken++;
					},
					token =>
					{
						Events.Add("revoke:" + token);
						shared?.Add(name + ":revoke");
						Active--;
					});
			}

			public void DemandChanged(bool demanded) => Toggle.Apply(demanded);
		}

		[Test]
		public void UpgradeGrantSwitchesTheConditionOnOncePerActorAndNeverStacks()
		{
			var demand = new EnemyProximityDemand();
			var gates = Enumerable.Range(0, 4).Select(_ => new Gate()).ToArray();
			foreach (var g in gates)
				demand.Register(g);

			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(2, IonPulse, true);
			demand.SetUpgrade(1, IonPulse, true);

			foreach (var g in gates)
			{
				Assert.That(g.Events, Is.EqualTo(new[] { "grant" }), "one grant for the first owner, none for the later ones");
				Assert.That(g.MaxActive, Is.EqualTo(1));
				Assert.That(g.Toggle.Granted, Is.True);
			}
		}

		[Test]
		public void AnActorCreatedWhileAnUpgradeIsOwnedIsGrantedAtCreationNotOneTickLate()
		{
			var demand = new EnemyProximityDemand();
			demand.SetUpgrade(1, Tesla, true);

			// First active tick: the gate is already on when Register returns, so the aura's first tick sees it enabled
			// and there is no off-then-on step and no second grant that could add a charge.
			var late = new Gate();
			demand.Register(late);
			Assert.That(late.Toggle.Granted, Is.True);
			Assert.That(late.Events, Is.EqualTo(new[] { "grant" }));

			demand.SetUpgrade(2, ChaosGas, true);
			demand.SetUpgrade(2, ChaosGas, true);
			Assert.That(late.Events, Is.EqualTo(new[] { "grant" }), "later announcements change nothing");
		}

		[Test]
		public void AnActorCreatedWhileNothingIsOwnedStartsOffAndIsNeverGrantedByTheFirstUnavailableReports()
		{
			var demand = new EnemyProximityDemand();
			var gate = new Gate();
			demand.Register(gate);
			foreach (var key in new[] { Tesla, IonPulse, Prismatic, ChaosGas, PsionicShields })
				demand.SetUpgrade(1, key, false);

			Assert.That(gate.Events, Is.Empty, "no grant, and nothing to revoke: no stale state");
			Assert.That(gate.Toggle.Granted, Is.False);
		}

		[Test]
		public void LosingTheLastUpgradeRevokesTheTokenItWasGrantedWithExactlyOnce()
		{
			var demand = new EnemyProximityDemand();
			var gate = new Gate();
			demand.Register(gate);
			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(2, Tesla, true);
			demand.SetUpgrade(1, Tesla, false);
			Assert.That(gate.Toggle.Granted, Is.True, "player 2 still owns it");

			demand.SetUpgrade(2, Tesla, false);
			demand.SetUpgrade(2, Tesla, false);
			Assert.That(gate.Events, Is.EqualTo(new[] { "grant", "revoke:100" }));
			Assert.That(gate.Active, Is.Zero);
			Assert.That(gate.Toggle.Granted, Is.False);
		}

		[Test]
		public void TurningOnOffOnAgainGrantsAFreshTokenAndRevokesEachOne()
		{
			var demand = new EnemyProximityDemand();
			var gate = new Gate();
			demand.Register(gate);

			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(1, Tesla, false);
			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(1, Tesla, false);

			Assert.That(gate.Events, Is.EqualTo(new[] { "grant", "revoke:100", "grant", "revoke:101" }));
			Assert.That(gate.MaxActive, Is.EqualTo(1));
		}

		[Test]
		public void EveryGateIsGrantedAndRevokedInRegistrationOrder()
		{
			var demand = new EnemyProximityDemand();
			var shared = new List<string>();
			foreach (var name in new[] { "a", "b", "c" })
				demand.Register(new Gate(shared, name));

			demand.SetUpgrade(1, Tesla, true);
			demand.SetUpgrade(1, Tesla, false);
			Assert.That(shared, Is.EqualTo(new[] { "a:grant", "b:grant", "c:grant", "a:revoke", "b:revoke", "c:revoke" }));
		}

		// ---- 2b. the staggered flip (Fable review S1, Orchestrator order) --------------------------------------------------------------

		static EnemyProximityDemand Staggered(int batch, int count, List<Listener> listeners, List<string> order = null)
		{
			var demand = new EnemyProximityDemand(batch);
			for (var i = 0; i < count; i++)
			{
				var listener = new Listener("l" + i, order);
				listeners.Add(listener);
				demand.Register(listener);
			}

			// Registration tells each listener "false" at once.
			foreach (var l in listeners)
				l.Calls.Clear();

			order?.Clear();
			return demand;
		}

		[Test]
		public void AStaggeredFlipTellsNobodyInTheFlipTickAndAtMostTheBatchPerTickAfterwards()
		{
			var listeners = new List<Listener>();
			var order = new List<string>();
			var demand = Staggered(6, 20, listeners, order);

			demand.SetUpgrade(1, Tesla, true);
			Assert.That(demand.Demanded, Is.True, "the truth flips at once; only the delivery is spread");
			Assert.That(order, Is.Empty, "the flip tick itself delivers nothing");
			Assert.That(demand.PendingCount, Is.EqualTo(20));

			var perTick = new List<int>();
			while (demand.PendingCount > 0)
			{
				var before = order.Count;
				demand.Step();
				perTick.Add(order.Count - before);
			}

			Assert.That(perTick, Is.EqualTo(new[] { 6, 6, 6, 2 }));
			Assert.That(order, Is.EqualTo(Enumerable.Range(0, 20).Select(i => "l" + i).ToArray()), "registration order");
			Assert.That(listeners.All(l => l.Calls.SequenceEqual(new[] { true })), Is.True, "each listener told exactly once");
		}

		[Test]
		public void ARampOfAThousandListenersTakesOneHundredSixtySevenTicksAndNeverExceedsSixPerTick()
		{
			var listeners = new List<Listener>();
			var demand = Staggered(6, 1000, listeners);

			foreach (var direction in new[] { true, false })
			{
				demand.SetUpgrade(1, Tesla, direction);
				var ticks = 0;
				var max = 0;
				var total = 0;
				while (demand.PendingCount > 0)
				{
					var before = listeners.Sum(l => l.Calls.Count);
					demand.Step();
					var delivered = listeners.Sum(l => l.Calls.Count) - before;
					max = Math.Max(max, delivered);
					total += delivered;
					ticks++;
				}

				Assert.That(ticks, Is.EqualTo(167), "1000 listeners at 6 per tick");
				Assert.That(max, Is.EqualTo(6));
				Assert.That(total, Is.EqualTo(1000));
			}

			Assert.That(listeners.All(l => l.Calls.SequenceEqual(new[] { true, false })), Is.True);
		}

		[Test]
		public void AReversalDuringTheRampOnlyUndoesTheListenersAlreadyTold()
		{
			var listeners = new List<Listener>();
			var order = new List<string>();
			var demand = Staggered(4, 10, listeners, order);

			demand.SetUpgrade(1, Tesla, true);
			demand.Step(); // l0..l3 told true
			demand.SetUpgrade(1, Tesla, false);
			Assert.That(demand.PendingCount, Is.EqualTo(4), "only the four that were told true still differ from the new state");

			order.Clear();
			demand.Step();
			Assert.That(order, Is.EqualTo(new[] { "l0", "l1", "l2", "l3" }));
			Assert.That(listeners.Take(4).All(l => l.Calls.SequenceEqual(new[] { true, false })), Is.True);
			Assert.That(listeners.Skip(4).All(l => l.Calls.Count == 0), Is.True, "never reached by the first direction, nothing to undo");
		}

		[Test]
		public void AListenerRegisteredDuringTheRampIsToldTheTargetAtOnce()
		{
			var listeners = new List<Listener>();
			var demand = Staggered(2, 6, listeners);
			demand.SetUpgrade(1, Tesla, true);
			demand.Step();

			var late = new Listener("late");
			demand.Register(late);
			Assert.That(late.Calls, Is.EqualTo(new[] { true }));

			while (demand.PendingCount > 0)
				demand.Step();

			Assert.That(late.Calls, Is.EqualTo(new[] { true }), "not told twice");
		}

		[Test]
		public void AListenerThatLeavesWhileQueuedIsSkippedAndDoesNotCountTowardTheBatch()
		{
			var listeners = new List<Listener>();
			var order = new List<string>();
			var demand = Staggered(2, 4, listeners, order);
			demand.SetUpgrade(1, Tesla, true);
			demand.Unregister(listeners[0]);

			demand.Step();
			Assert.That(order, Is.EqualTo(new[] { "l1", "l2" }), "the leaver is skipped and the batch still delivers two");
			Assert.That(listeners[0].Calls, Is.Empty);
		}

		[Test]
		public void ABatchOfZeroTellsEveryListenerInTheFlipTick()
		{
			var listeners = new List<Listener>();
			var demand = Staggered(0, 5, listeners);
			demand.SetUpgrade(1, Tesla, true);
			Assert.That(listeners.All(l => l.Calls.SequenceEqual(new[] { true })), Is.True);
			Assert.That(demand.PendingCount, Is.EqualTo(0));
		}

		[Test]
		public void TheCodeDefaultTellsEveryoneAtOnce()
		{
			Assert.That(new EnemyProximityDemandInfo().FlipBatchPerTick, Is.EqualTo(0), "off in code, armed in yaml");
		}

		[Test, Explicit("Print-only: bookkeeping cost of a 1000-listener flip. The per-actor cost (trigger registration and bin scan) is not here; it shows in SIM-AGG once the pin has it.")]
		public void PrintTheBookkeepingCostOfAThousandListenerFlip()
		{
			foreach (var batch in new[] { 0, 6 })
			{
				var listeners = new List<Listener>();
				var demand = Staggered(batch, 1000, listeners);

				// Warm up the JIT outside the timed region.
				demand.SetUpgrade(1, "warm", true);
				demand.Step();
				while (demand.PendingCount > 0)
					demand.Step();
				demand.SetUpgrade(1, "warm", false);
				while (demand.PendingCount > 0)
					demand.Step();

				var worstTick = 0.0;
				var calls = 0;
				var watch = System.Diagnostics.Stopwatch.StartNew();
				demand.SetUpgrade(1, Tesla, true);
				worstTick = Math.Max(worstTick, watch.Elapsed.TotalMilliseconds);
				calls++;
				while (demand.PendingCount > 0)
				{
					watch.Restart();
					demand.Step();
					worstTick = Math.Max(worstTick, watch.Elapsed.TotalMilliseconds);
					calls++;
				}

				TestContext.Progress.WriteLine($"EnemyProximityDemand flip: batch={batch} listeners=1000 worst tick {worstTick:F3} ms over {calls} step(s) (bookkeeping only)");
			}
		}

		// ---- 3. yaml wiring pins ------------------------------------------------------------------------------------------------------

		static string Packaging(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", file)).Replace("\r\n", "\n");

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Node
		{
			public string Name;
			public string Value;
			public readonly List<string> Lines = [];
		}

		// Top-level nodes: an unindented line ending in ':' starts one, everything after it (comments, blank lines included) belongs to it.
		static List<Node> TopLevel(string text)
		{
			var result = new List<Node>();
			Node current = null;
			foreach (var line in text.Split('\n'))
			{
				var t = line.TrimEnd();
				if (t.Length > 0 && line[0] != '\t' && line[0] != ' ' && line[0] != '#' && t.EndsWith(':'))
				{
					current = new Node { Name = t.TrimEnd(':') };
					result.Add(current);
					continue;
				}

				current?.Lines.Add(line);
			}

			return result;
		}

		// Sub-nodes: lines indented by exactly one tab start one (Name: Value); deeper lines belong to it.
		static List<Node> SubNodes(Node node)
		{
			var result = new List<Node>();
			Node current = null;
			foreach (var line in node.Lines)
			{
				if (line.Length > 1 && line[0] == '\t' && line[1] != '\t' && line[1] != '#' && line[1] != ' ')
				{
					var text = line.Substring(1).TrimEnd();
					var colon = text.IndexOf(':');
					current = new Node { Name = colon < 0 ? text : text.Substring(0, colon), Value = colon < 0 ? "" : text.Substring(colon + 1).Trim() };
					result.Add(current);
					continue;
				}

				current?.Lines.Add(line);
			}

			return result;
		}

		static string Field(Node sub, string field)
		{
			var prefix = "\t\t" + field + ":";
			var hits = sub.Lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToList();
			Assert.That(hits.Count, Is.LessThanOrEqualTo(1), sub.Name + " sets " + field + " more than once");
			return hits.Count == 0 ? null : hits[0].Substring(prefix.Length).Trim();
		}

		static string[] Items(string value) => value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();

		static Node TopNode(string text, string name)
		{
			var nodes = TopLevel(text).Where(n => n.Name == name).ToList();
			Assert.That(nodes.Count, Is.EqualTo(1), name + " must be defined exactly once in its file");
			return nodes[0];
		}

		static readonly string[] ConsumerFiles =
		[
			"redalert2.yaml", "ra2-shared-templates.yaml", "ra2-allies-templates.yaml", "ra2-yuri-templates.yaml",
		];

		// The consumer templates: every top-level node of the four consumer files that inherits ^EnemyInProximity.
		static List<Node> ConsumerNodes() =>
			ConsumerFiles.SelectMany(f => TopLevel(Packaging(f)))
				.Where(n => SubNodes(n).Any(s => s.Name.StartsWith("Inherits", StringComparison.Ordinal) && s.Value == "^EnemyInProximity"))
				.ToList();

		static string[] WatcherList()
		{
			var player = TopNode(Packaging("player.yaml"), "Player");
			var watcher = SubNodes(player).Where(s => s.Name == "EnemyProximityUpgradeWatcher").ToList();
			Assert.That(watcher.Count, Is.EqualTo(1), "player.yaml: one EnemyProximityUpgradeWatcher on Player");
			return Items(Field(watcher[0], "Prerequisites"));
		}

		[Test]
		public void TheTemplateGatesTheAuraOnTheDemandConditionAndSomethingGrantsIt()
		{
			var template = TopNode(Packaging("defaults.yaml"), "^EnemyInProximity");
			var subs = SubNodes(template);

			var aura = subs.Single(s => s.Name == "PhysicalStateAura@EnemyProximity");
			Assert.That(Field(aura, "RequiresCondition"), Is.EqualTo("EnemyProximityDemand"));
			Assert.That(Field(aura, "PhysicalStateName"), Is.EqualTo("EnemyProximity"));
			Assert.That(Field(aura, "Interval"), Is.EqualTo("1"), "behaviour where active is unchanged");
			Assert.That(Field(aura, "FalloffRanges"), Is.EqualTo("10000, 8000, 6000, 4000, 2000"));
			Assert.That(Field(aura, "FalloffAmounts"), Is.EqualTo("4, 8, 12, 16, 20"));
			Assert.That(Field(aura, "ValidRelationships"), Is.EqualTo("Enemy"));

			var gate = subs.Single(s => s.Name == "GrantConditionOnEnemyProximityDemand@EnemyProximity");
			Assert.That(Field(gate, "Condition"), Is.EqualTo("EnemyProximityDemand"));
		}

		[Test]
		public void TheAuraTemplateStaysOnUnitsAndDefencesAndTheInfantryOverrideKeepsOnlyItsAmounts()
		{
			var defaults = Packaging("defaults.yaml");
			var inheritors = TopLevel(defaults)
				.Where(n => SubNodes(n).Any(s => s.Name.StartsWith("Inherits", StringComparison.Ordinal) && s.Value == "^EnemyInProximity"))
				.Select(n => n.Name)
				.OrderBy(n => n, StringComparer.Ordinal)
				.ToArray();
			Assert.That(inheritors, Is.EqualTo(new[] { "^BasicDefense", "^BasicUnit" }));

			// The one other aura line is the infantry quarter-strength override, which must not restate (or drop) the gate.
			var auraNodes = TopLevel(defaults)
				.SelectMany(n => SubNodes(n).Where(s => s.Name == "PhysicalStateAura@EnemyProximity").Select(s => (Owner: n.Name, Sub: s)))
				.ToList();
			Assert.That(auraNodes.Select(a => a.Owner).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Has.Length.EqualTo(2));
			var overrides = auraNodes.Where(a => a.Owner != "^EnemyInProximity").ToList();
			Assert.That(overrides.Count, Is.EqualTo(1));
			Assert.That(Field(overrides[0].Sub, "FalloffAmounts"), Is.EqualTo("1, 2, 3, 4, 5"));
			Assert.That(Field(overrides[0].Sub, "RequiresCondition"), Is.Null);
		}

		[Test]
		public void TheWorldCountsAndEveryPlayerWatches()
		{
			var world = TopNode(Packaging("world.yaml"), "World");
			Assert.That(SubNodes(world).Count(s => s.Name == "EnemyProximityDemand"), Is.EqualTo(1));

			var player = TopNode(Packaging("player.yaml"), "Player");
			Assert.That(SubNodes(player).Any(s => s.Name == "TechTree"), Is.True, "the watcher requires the tech tree");
		}

		[Test]
		public void TheWorldDeliversTheDemandFlipSixListenersPerTick()
		{
			var world = TopNode(Packaging("world.yaml"), "World");
			var demand = SubNodes(world).Single(s => s.Name == "EnemyProximityDemand");
			Assert.That(Field(demand, "FlipBatchPerTick"), Is.EqualTo("6"), "armed in yaml, off (0) in code");
		}

		[Test]
		public void TheWatcherListsExactlyTheUnlocksOfTheConsumerTemplates()
		{
			var consumers = ConsumerNodes();

			// Soviets (redalert2.yaml and the shared RA2 pack), Allies (ion pulse, prismatic barrier), Yuri (chaos gas, psionic shields).
			Assert.That(consumers.Count, Is.EqualTo(6), "consumer templates: " + string.Join(", ", consumers.Select(c => c.Name)));

			var unlocks = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var consumer in consumers)
			{
				var own = SubNodes(consumer)
					.Where(s => s.Name.StartsWith("GrantConditionOnPrerequisite@", StringComparison.Ordinal))
					.SelectMany(s => Items(Field(s, "Prerequisites")))
					.ToList();
				Assert.That(own, Is.Not.Empty, consumer.Name + " reads the proximity state but has no upgrade prerequisite: the watcher cannot see it");
				foreach (var p in own)
					unlocks.Add(p);
			}

			Assert.That(unlocks, Is.EqualTo(new SortedSet<string>(StringComparer.Ordinal) { Tesla, IonPulse, Prismatic, ChaosGas, PsionicShields }));
			Assert.That(new SortedSet<string>(WatcherList(), StringComparer.Ordinal), Is.EqualTo(unlocks), "player.yaml EnemyProximityUpgradeWatcher.Prerequisites");
			Assert.That(WatcherList().Length, Is.EqualTo(5), "no duplicates");
		}

		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null)
			{
				if (File.Exists(Path.Combine(dir.FullName, "mods", "cameo", "mod.yaml")) && Directory.Exists(Path.Combine(dir.FullName, "OpenRA.Mods.Cameo")))
					return dir.FullName;

				dir = dir.Parent;
			}

			return null;
		}

		[Test]
		public void NoOtherYamlReadsTheEnemyProximityState()
		{
			var root = RepoRoot();
			if (root == null)
				Assert.Ignore("not run inside the repository tree");

			var allowed = new[]
			{
				"mods/cameo/rules/defaults.yaml", "mods/cameo/rules/redalert2.yaml",
				"mods/cameo/ContentPacks/RedAlert2/Shared/yaml/templates.yaml",
				"mods/cameo/ContentPacks/RedAlert2/Allies/yaml/templates.yaml",
				"mods/cameo/ContentPacks/RedAlert2/Yuri/yaml/templates.yaml",

				// GENERALS (PR 800, reviewed 2026-12-24): the USA file holds a copy of the Soviet tesla discharge template with the same unlock (pinned below); the other one only inherits the aura.
				"mods/cameo/ContentPacks/Generals/USA/yaml/templates.yaml",
				"mods/cameo/ContentPacks/Generals/yaml/templates.yaml",
			};

			var reads = new Regex(@"\bEnemyIn(Max)?Proximity\b|PhysicalStateName:\s*EnemyProximity\b");
			var strangers = new List<string>();
			foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "mods", "cameo"), "*.yaml", SearchOption.AllDirectories))
			{
				var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
				if (allowed.Contains(rel))
					continue;

				if (reads.IsMatch(File.ReadAllText(file)))
					strangers.Add(rel);
			}

			Assert.That(strangers, Is.Empty, "a new reader of the EnemyProximity state must add its unlock to the EnemyProximityUpgradeWatcher list in player.yaml and to this test");

			var copies = TopLevel(File.ReadAllText(Path.Combine(root, "mods/cameo/ContentPacks/Generals/USA/yaml/templates.yaml")).Replace("\r\n", "\n"))
				.Where(n => n.Lines.Any(l => reads.IsMatch(l))).ToList();
			Assert.That(copies.Select(n => n.Name), Is.EqualTo(new[] { "^GeneralsCopy_tpl_RA2SovietsTeslaDischargeArmor" }));
			Assert.That(SubNodes(copies[0]).Where(s => s.Name.StartsWith("GrantConditionOnPrerequisite@", StringComparison.Ordinal)).SelectMany(s => Items(Field(s, "Prerequisites"))),
				Is.EqualTo(new[] { Tesla }), "the copy opens with an unlock the watcher already lists");
			var shell = TopLevel(File.ReadAllText(Path.Combine(root, "mods/cameo/ContentPacks/Generals/yaml/templates.yaml")).Replace("\r\n", "\n"))
				.SelectMany(n => n.Lines).Where(l => reads.IsMatch(l)).Select(l => l.Trim());
			Assert.That(shell, Is.EqualTo(new[] { "Inherits@EnemyInProximity: ^EnemyInProximity" }), "no read of the state, only the aura");
		}

		// ---- 4. code pins ---------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheGateFallsBackToAlwaysOnAndLeavesTheWorldWhenItsActorIsDisposed()
		{
			var gate = Source("mods/Cameo/Traits/GrantConditionOnEnemyProximityDemand.cs");
			Assert.That(gate, Does.Contain("TraitOrDefault<EnemyProximityDemand>()"));
			Assert.That(gate, Does.Contain("if (demand == null)\n\t\t\t{\n\t\t\t\tApply(true);"), "no world trait: the aura stays on, as before this change");
			Assert.That(gate, Does.Contain("demand.Register(this);"));
			Assert.That(gate, Does.Contain("demand?.Unregister(this);"));
			Assert.That(gate, Does.Contain("toggle.Apply(on);"), "grant and revoke go through the toggle, in the caller's step");
			Assert.That(gate, Does.Not.Contain("Task").And.Not.Contain("Queue"), "nothing is deferred to a later tick");
		}

		[Test]
		public void TheWatcherRegistersOneTechTreeKeyPerPrerequisiteAndReportsTheStateAtRegistration()
		{
			var watcher = Source("mods/Cameo/Traits/EnemyProximityUpgradeWatcher.cs");
			Assert.That(watcher, Does.Contain("techTree.Add(key, [prerequisite], 0, this);"));
			Assert.That(watcher, Does.Contain("techTree.HasPrerequisites([prerequisite])"));
			Assert.That(watcher, Does.Contain("demand?.SetUpgrade(self.ActorID, key, true);"));
			Assert.That(watcher, Does.Contain("demand?.SetUpgrade(self.ActorID, key, false);"));
		}
	}
}
