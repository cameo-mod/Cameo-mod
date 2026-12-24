#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using FarField = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.McvFarField;
using FieldScore = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.FieldScore;
using McvFieldSide = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.McvFieldSide;

namespace OpenRA.Mods.Cameo.Test
{
	// MCV-FAR-FIELD-01 (row mcv_far_field_01; USER 12-23): the MCV takes the far field, the base crawls to the near one. The crawl start gate splits the fields for both sides.
	[TestFixture]
	public sealed class McvFarField01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";
		const int MinHops = 3;
		const int Tau = 10;
		const int Limit = 3;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static FieldScore Field(int index, int x, int y, int value, int hops) => new(index, new CPos(x, y), value, hops, 0, 0, 0);

		// The crawl's answer with its real start gate: window = the learned limit inside the crawl cap, or the yard band; then the crawl's parks.
		static McvFieldSide SideOf(int hops, int limit, bool yardBand = false, bool beyondCap = false, bool parked = false, bool taken = false)
		{
			var inWindow = CrawlStartGate.Eligible(hops, yardBand, taken, true, limit, beyondCap);
			return FarField.Side(inWindow && !parked, inWindow);
		}

		// The real MCV gate for a free field: the old hop floor and yard band, then the fields the row opens.
		static bool Gate(int hops, McvFieldSide side, bool rowOn, bool yardBand = false) =>
			ExpansionPlannerBotModule.McvLongSiteEligible(hops, MinHops, yardBand, false, false, false) || (rowOn && FarField.Opens(hops, false, side));

		// The pick loop of McvExpansionSite without a world: the real McvSite and OfferNear. TheModelStillMatchesThePlanner pins the lines this copies.
		static int Ask(bool rowOn, IReadOnlyList<FieldScore> fields, CPos mcv, Func<FieldScore, McvFieldSide> side, ICollection<int> refused, ICollection<int> enemyHalf,
			ICollection<int> noRoute, List<int> routes)
		{
			const int Attempts = 3;
			var minHops = rowOn ? 1 : MinHops;
			var nearTier = false;
			var enemyHalfAllowed = false;
			var rejected = new HashSet<int>();
			bool Eligible(FieldScore f) =>
				Gate(f.Hops, side(f), rowOn) && !(rowOn && (side(f) != McvFieldSide.Far) != nearTier)
				&& !refused.Contains(f.Index) && !rejected.Contains(f.Index) && (enemyHalfAllowed || !enemyHalf.Contains(f.Index));

			var ownSidePick = ExpansionPlannerBotModule.McvSite(fields, mcv, minHops, Tau, Eligible);
			if (ownSidePick is null)
				enemyHalfAllowed = true;

			for (var attempt = 0; attempt < Attempts; attempt++)
			{
				var pick = attempt == 0 && ownSidePick is FieldScore cached ? cached : ExpansionPlannerBotModule.McvSite(fields, mcv, minHops, Tau, Eligible);
				if (pick is null && !enemyHalfAllowed)
				{
					enemyHalfAllowed = true;
					pick = ExpansionPlannerBotModule.McvSite(fields, mcv, minHops, Tau, Eligible);
				}

				if (FarField.OfferNear(rowOn, nearTier, pick is not null, attempt, Attempts))
				{
					nearTier = true;
					enemyHalfAllowed = false;
					var nearPick = ExpansionPlannerBotModule.McvSite(fields, mcv, minHops, Tau, Eligible);
					if (nearPick is null)
					{
						enemyHalfAllowed = true;
						nearPick = ExpansionPlannerBotModule.McvSite(fields, mcv, minHops, Tau, Eligible);
					}

					if (nearPick is null)
						nearTier = false;
					else
						pick = nearPick;
				}

				if (pick is not FieldScore s)
					return -1;

				routes.Add(s.Index);
				if (noRoute.Contains(s.Index))
				{
					rejected.Add(s.Index);
					continue;
				}

				return s.Index;
			}

			return -1;
		}

		static readonly int[] None = Array.Empty<int>();

		// Game cf165f74 at tick 11661: main yard 10,44, the MCV at 31,38. Field 10 lies 17 cells from the yard. Field 13 lies in the enemy half.
		static readonly CPos GameMcv = new(31, 38);
		static readonly FieldScore[] GameFields = { Field(10, 8, 61, 34, 3), Field(1, 33, 11, 53, 4), Field(13, 68, 59, 51, 8) };

		static int GameAsk(bool rowOn, ICollection<int> refused, ICollection<int> noRoute) =>
			Ask(rowOn, GameFields, GameMcv, f => SideOf(f.Hops, Limit), refused, new[] { 13 }, noRoute, new List<int>());

		[Test]
		public void InTheGameTheMcvNoLongerTakesTheFieldNextToTheMainBase()
		{
			// Field 1 was not the pick in the game although it had the best score; the log does not say why. So it is refused here.
			Assert.That(GameAsk(false, new[] { 1 }, None), Is.EqualTo(10), "today: three hops count as an MCV field");
			Assert.That(GameAsk(true, new[] { 1 }, None), Is.EqualTo(13), "the far field comes first");
			Assert.That(GameAsk(true, None, None), Is.EqualTo(1), "the own half still comes before the enemy half");
		}

		[Test]
		public void WithoutASafeFarFieldTheNearOneIsOffered()
		{
			Assert.That(GameAsk(true, new[] { 1, 13 }, None), Is.EqualTo(10), "every far field refused");
			Assert.That(GameAsk(true, new[] { 1 }, new[] { 13 }), Is.EqualTo(10), "no safe route to the only far field left");
			Assert.That(GameAsk(true, None, new[] { 1, 13 }), Is.EqualTo(10), "two far fields without a route: the last try goes to the near one");
		}

		[Test]
		public void EveryFreeFieldHasAnOwnerAtEveryLearnedLimit()
		{
			for (var limit = CrawlStartGate.MinStartHops; limit <= CrawlStartGate.MaxStartHops; limit++)
				for (var hops = 1; hops <= 8; hops++)
					foreach (var yardBand in new[] { false, true })
						foreach (var beyondCap in new[] { false, true })
							foreach (var parked in new[] { false, true })
							{
								var side = SideOf(hops, limit, yardBand, beyondCap, parked);
								var text = $"limit {limit}, hops {hops}, band {yardBand}, beyond cap {beyondCap}, parked {parked}";
								Assert.That(side == McvFieldSide.Crawl || Gate(hops, side, true, yardBand), Is.True, "no owner: " + text);

								// The row only opens fields: whatever the old gate gave an MCV it still gives.
								if (Gate(hops, side, false, yardBand))
									Assert.That(Gate(hops, side, true, yardBand), Is.True, text);
							}
		}

		[Test]
		public void AFieldTheCrawlDoesNotTakeIsOpenToAnMcv()
		{
			// Two hops at a learned limit of 1: outside the crawl's window, below the old hop floor.
			var two = SideOf(2, 1);
			Assert.That(two, Is.EqualTo(McvFieldSide.Far));
			Assert.That(Gate(2, two, false), Is.False, "the gap of the old gate");
			Assert.That(Gate(2, two, true), Is.True);
			var fields = new[] { Field(0, 20, 20, 30, 2) };
			Assert.That(Ask(true, fields, new CPos(10, 10), f => SideOf(f.Hops, 1), None, None, None, new List<int>()), Is.EqualTo(0), "the hop floor of McvSite is gone with the row on");
			Assert.That(Ask(false, fields, new CPos(10, 10), f => SideOf(f.Hops, 1), None, None, None, new List<int>()), Is.EqualTo(-1));

			// A park only the crawl knows, inside the yard band: near, so after the far fields, but no longer without an owner.
			var bandParked = SideOf(2, Limit, true, false, true);
			Assert.That(bandParked, Is.EqualTo(McvFieldSide.CrawlParked));
			Assert.That(Gate(2, bandParked, false, true), Is.False);
			Assert.That(Gate(2, bandParked, true, true), Is.True);
			var both = new[] { Field(0, 12, 12, 60, 2), Field(1, 60, 60, 20, 7) };
			McvFieldSide Parked(FieldScore f) => SideOf(f.Hops, Limit, f.Index == 0, false, f.Index == 0);
			Assert.That(Ask(true, both, new CPos(10, 10), Parked, None, None, None, new List<int>()), Is.EqualTo(1), "the far field first");
			Assert.That(Ask(true, both, new CPos(10, 10), Parked, new[] { 1 }, None, None, new List<int>()), Is.EqualTo(0), "then the parked near one");

			// The yard band admits a crawl start at any hop count: the crawl's own answer, not a second hop test.
			Assert.That(SideOf(5, 1, true), Is.EqualTo(McvFieldSide.Crawl));

			Assert.That(FarField.Opens(0, false, McvFieldSide.CrawlParked), Is.False, "already in reach: it needs a refinery, not an MCV");
			Assert.That(FarField.Opens(2, true, McvFieldSide.Far), Is.False, "next to an allied yard");
			Assert.That(FarField.Opens(2, false, McvFieldSide.Crawl), Is.False, "the crawl takes it now");
		}

		[Test]
		public void ARunningTripIsNeverOnTheCrawlsSide()
		{
			// The lease reserves the field for the crawl, so a trip to a near or parked field stays valid when the park ends or the limit grows.
			for (var hops = 1; hops <= 8; hops++)
			{
				var side = SideOf(hops, 4, true, false, false, true);
				Assert.That(side, Is.EqualTo(McvFieldSide.Far));
				Assert.That(Gate(hops, side, true, true), Is.True, $"hops {hops}");
			}
		}

		[Test]
		public void WithoutTheMainYardThereIsNoOrder()
		{
			var home = new CPos(11, 45);
			Assert.That(FarField.HomeYardStands(new[] { new CPos(10, 44) }, home, 14), Is.True);
			Assert.That(FarField.HomeYardStands(new[] { new CPos(55, 39) }, home, 14), Is.False, "only an expansion yard is left");
			Assert.That(FarField.HomeYardStands(Array.Empty<CPos>(), home, 14), Is.False, "no yard at all");
			Assert.That(FarField.HomeYardStands(new[] { new CPos(25, 45) }, home, 14), Is.True, "exactly at the range");
			Assert.That(FarField.HomeYardStands(new[] { new CPos(26, 45) }, home, 14), Is.False);
		}

		[Test]
		public void TheNearFieldsAreOfferedOnceAndOnlyWhenNeeded()
		{
			Assert.That(FarField.OfferNear(true, false, true, 0, 3), Is.False, "a far field was found");
			Assert.That(FarField.OfferNear(true, false, true, 1, 3), Is.False);
			Assert.That(FarField.OfferNear(true, false, true, 2, 3), Is.True, "the last try");
			Assert.That(FarField.OfferNear(true, false, true, 1, 2), Is.True, "the last try without the safe-path policy");
			Assert.That(FarField.OfferNear(true, false, false, 0, 3), Is.True, "no far field at all");
			Assert.That(FarField.OfferNear(true, true, false, 1, 3), Is.False, "already offered");
			Assert.That(FarField.OfferNear(false, false, false, 2, 3), Is.False, "row off or main yard lost");
		}

		[Test]
		public void OverManyMapsTheRowOnlyReordersTheOfferAndAddsNoRouteSearch()
		{
			for (var seed = 0; seed < 400; seed++)
			{
				var random = new Random(seed);
				var limit = 1 + seed % 4;
				var fields = Enumerable.Range(0, random.Next(0, 9)).Select(i => Field(i, random.Next(100), random.Next(100), random.Next(1, 80), random.Next(1, 9))).ToArray();
				int[] Some(int oneIn) => fields.Where(_ => random.Next(oneIn) == 0).Select(f => f.Index).ToArray();
				var refused = Some(4);
				var enemyHalf = Some(3);
				var noRoute = Some(3);
				var parked = Some(4);
				var mcv = new CPos(random.Next(100), random.Next(100));
				McvFieldSide Side(FieldScore f) => SideOf(f.Hops, limit, false, false, parked.Contains(f.Index));

				var routes = new List<int>();
				var on = Ask(true, fields, mcv, Side, refused, enemyHalf, noRoute, routes);
				Assert.That(routes.Count, Is.LessThanOrEqualTo(3), $"seed {seed}: no more route searches than today");
				Assert.That(routes.All(i => Gate(fields[i].Hops, Side(fields[i]), true)), Is.True, $"seed {seed}: only fields the gate passes");

				var open = fields.Where(f => Gate(f.Hops, Side(f), true) && !refused.Contains(f.Index)).ToArray();
				var far = open.Where(f => Side(f) == McvFieldSide.Far).ToArray();
				if (on >= 0 && Side(fields[on]) != McvFieldSide.Far)
				{
					var tried = far.Count(f => routes.Contains(f.Index));
					Assert.That(tried == far.Length || tried == 2, Is.True, $"seed {seed}: a near field only after every far one or after two far tries");
				}

				if (on < 0)
				{
					var nearOpen = open.Where(f => Side(f) != McvFieldSide.Far).ToArray();
					Assert.That(nearOpen.Length == 0 || routes.Any(i => Side(fields[i]) != McvFieldSide.Far), Is.True, $"seed {seed}: no fallback before a near field was tried");
				}

				// Only far fields, or only near ones, and none the old gate refused: the row changes nothing.
				if ((far.Length == 0 || far.Length == open.Length) && open.All(f => f.Hops >= MinHops))
				{
					var offRoutes = new List<int>();
					Assert.That(on, Is.EqualTo(Ask(false, fields, mcv, Side, refused, enemyHalf, noRoute, offRoutes)), $"seed {seed}");
					Assert.That(routes, Is.EqualTo(offRoutes), $"seed {seed}: the same tries in the same order");
				}
			}
		}

		[Test]
		public void TheModelStillMatchesThePlanner()
		{
			var planner = Source(Planner + ".cs");
			Assert.That(planner, Does.Contain("public readonly bool McvFarField = false;"), "code default off");

			var gateText = Section(planner, "bool LongMcvFieldEligible(FieldScore field, CPos[] reservationCenters, FieldScore? activeCrawl, McvExpandContext x)", "IEnumerable<FieldScore> FreeLongMcvFields()");
			Assert.That(gateText, Does.Contain("if (!result && McvFarFieldOn && !parked && !reserved && !allyExcluded && !ActiveCrawlDestination(field.Center, activeCrawl))\n" +
				"\t\t\t\treturn McvFarField.Opens(field.Hops, McvFieldNextToAllyYard(field.Center, x), McvFieldSideOf(field));"),
				"occupancy, reservations, shared parks and the active crawl still refuse");

			var site = Section(planner, "CPos? IBotMcvExpansionSiteProvider.McvExpansionSite(Actor mcv)", "bool ScalingDeployCellExists(");
			Assert.That(site, Does.Contain("var farFirst = McvFarFieldFirst();"), "read once per ask");
			Assert.That(site, Does.Contain("var minHops = McvFarFieldOn ? 1 : Info.McvMinHops;"));
			Assert.That(site, Does.Not.Contain("McvSite(LastScores, mcv.Location, Info.McvMinHops,"), "no second hop floor behind the gate");
			var gate = site.IndexOf("if (!LongMcvFieldEligible(f, mcv.ActorID))\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			var split = site.IndexOf("if (farFirst && (McvFieldSideOf(f) != McvFieldSide.Far) != nearTier)\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			var zone = site.IndexOf("if (safe != null && (rejected.Contains(f.Index)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			var parked = site.IndexOf("if (YardFieldBlocked(mcv, f.Center))", StringComparison.Ordinal);
			Assert.That(parked, Is.GreaterThan(gate), "the bound field veto follows the original eligibility gate");
			Assert.That(split, Is.GreaterThan(parked));
			Assert.That(zone, Is.GreaterThan(split), "the zone, half, path and deploy tests are not repeated for a field of the other tier");

			var half = site.IndexOf("if (pick is null && safe != null && TeamClaimHalfOn && !enemyHalfAllowed)", StringComparison.Ordinal);
			var near = site.IndexOf("if (McvFarField.OfferNear(farFirst, nearTier, pick is not null, attempt, safe != null ? 3 : 2))", StringComparison.Ordinal);
			var none = site.IndexOf("if (pick is not FieldScore s)", StringComparison.Ordinal);
			Assert.That(half, Is.GreaterThan(0));
			Assert.That(near, Is.GreaterThan(half), "the enemy half is asked first");
			Assert.That(none, Is.GreaterThan(near), "the near fields come before the fallback");
			Assert.That(site, Does.Contain("attempt < (safe != null ? 3 : 2)"), "the same number of tries");
		}

		[Test]
		public void TheRequestAndTheHandOutShareTheCrawlsOwnAnswer()
		{
			var planner = Source(Planner + ".cs");
			var scan = Section(planner, "IEnumerable<FieldScore> FreeLongMcvFields()", "bool IBotMcvExpansionOpportunityProvider.HasLongMcvOpportunity()");
			Assert.That(scan, Does.Contain("if (farFirst && McvFieldSideOf(field) != McvFieldSide.Far)"));
			Assert.That(scan, Does.Contain("if (!far && near != null)"), "the near fields count only when no other field is free");
			Assert.That(planner, Does.Contain("LastScores.Any(f => f.Center == savedLease.Center && LongMcvFieldEligible(f, mcv.ActorID))"), "a running trip is checked by the same gate");

			var part = Source(Planner + ".McvFarField01.cs");
			Assert.That(part, Does.Contain("bool McvFarFieldOn => Info.McvFarField && CrawlPlacementAnchorsOn && !ablateMcvFarField.Off(player, AblationIds.McvFarField01);"));
			var side = Section(part, "McvFieldSide McvFieldSideOf(FieldScore field)", "bool McvFieldNextToAllyYard(");
			Assert.That(side, Does.Contain("CrawlGoalContext(out var yards, out var claims);"), "the claim snapshot the crawl judges with");
			Assert.That(side, Does.Contain("var startsNow = CrawlLookaheadEligible(field, yards, claims);"), "the crawl's real admission");
			Assert.That(side, Does.Not.Contain("Hops"), "no second hop filter");
			Assert.That(part, Does.Not.Contain("pathFinder").And.Not.Contain("QueueOrder"), "no path search and no order");
			Assert.That(AblationIds.McvFarField01, Is.EqualTo("mcv_far_field_01"));
		}

		[Test]
		public void WithTheRowOffOrAblatedTheCrawlStartsAtItsOldReach()
		{
			// The generic YAML must not set the old field: then the ablated row, without a learned snapshot, reads the code default 2.
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tMcvFarField: true\n"), "armed for the generic bots");
			Assert.That(ai, Does.Not.Contain("\t\tCrawlStartHops:"));
			Assert.That(ai, Does.Not.Contain("\t\tMcvFarFieldStartHops:"));

			var info = new ExpansionPlannerBotModuleInfo();
			int StartHops(bool rowOn, IBotLearnedKnobs learned) => RefineryLearn.Resolve(learned, CrawlStartGate.StartHopsKnob,
				CrawlStartGate.ClampStartHops(FarField.StartHopsPrior(rowOn, info.McvFarFieldStartHops, info.CrawlStartHops)), CrawlStartGate.MinStartHops, CrawlStartGate.MaxStartHops);

			Assert.That(StartHops(false, null), Is.EqualTo(2), "ablated, no snapshot");
			Assert.That(StartHops(true, null), Is.EqualTo(3));
			Assert.That(StartHops(false, new Knobs(1500)), Is.EqualTo(3), "a learned factor applies to either prior");
			Assert.That(StartHops(true, new Knobs(500)), Is.EqualTo(2));
			Assert.That(StartHops(true, new Knobs(2000)), Is.EqualTo(4), "inside the bounds 1..4");
			Assert.That(Source(Planner + ".CrawlReach.cs"), Does.Contain("var prior = McvFarField.StartHopsPrior(McvFarFieldOn, Info.McvFarFieldStartHops, Info.CrawlStartHops);"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  mcv_far_field_01: [crawl_placement_anchors]"));
			Assert.That(switches, Does.Contain("\n  mcv_far_field_01: restraint"));
			Assert.That(switches, Does.Contain("    ExpansionPlannerBotModule:\n      McvFarField: true\n"));
		}

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int value;
			public Knobs(int value) { this.value = value; }
			public bool TryResolvePermille(string knob, out int permille) { permille = value; return true; }
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}
	}
}
