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

// Generals bots buy promotions the way the original's AI buys sciences.
// Source: Zero Hour AIData.ini SideInfo SkillSet1/SkillSet2 and AIPlayer.cpp (doUpgradesAndSkills, lines 2952-2998):
// a skirmish AI picks one of its side's skill sets at random, then on every pass walks that set in order and
// buys each entry it is able to buy, skipping the ones it cannot buy yet.
// Our generals are picked in game (branchpick, then commander), so the side is read from the commander's
// prerequisite (usa_lasergeneral and so on). The lobby faction holds its Normal token from the first tick, so a bot buys
// as the Normal general until it names another one, then switches to that general's skill set.
// In the original every player is a general from the start, so this module also makes the pick: as soon as one of
// GeneralPicks is buildable it queues a random one. Picks cost 0 and take 0 ticks, so this does not wait on the unit
// builder's cash floor or on the unit budget pause.
// Our rank ladder is longer than the original's (11 levels against 5), so once the chosen set has nothing left
// to buy, the remaining points go to a random buildable promotion from ItemPrefixes.
// Supply buildings the way the original's scripts expand. SkirmishScripts.scb
// "<Side> Base Expansion Check" (enabled, evaluated every 7 s, a oneshot re-enabled by Timer-B) fires when the enemy has
// 2 or more "Supply Lines - Buildings" and we have 1 or fewer, or cash <= 7000, ours <= 3 and _ESCALATION >= 25, or
// cash <= 12000, ours <= 5 and _ESCALATION >= 60. It calls "Base Expand Start - H": if the supply source from
// AIPlayer::findSupplyCenter(25000) is safe (AIPlayer.cpp 988-993, 2180+: the nearest source holding at least the
// minimum with none of our supply buildings near it, not 60/40 closer to the enemy; the minimum halves down to 100
// when none qualifies), it gives the player cash (PLAYER_GIVE_MONEY 4000, GLA 3500), builds the side's defense and
// supply building by that source and sets Timer-B (and Timer-C with the Expanding flag for China and GLA).
// Our sources are resource fields; their value is density times PlayerResources ResourceValues.
// The stock Hard teams and a second
// builder. Keep rows rebuild units the way the original's teams are rebuilt: "China H Hackers" (one
// ChinaInfantryHacker a team, teamMaxInstances 12, once a Propaganda Center is built) and the "Alert Invasion Infantry" teams
// (PLAYER_HAS_COMPARISON_UNIT_TYPE_IN_TRIGGER_AREA: enemy "Infantry" >= 1 in [Skirmish]MyInnerPerimeter). The inner perimeter is a
// polygon drawn per map and start; the new term 'enemyinfantry R' counts enemy infantry within R cells of the base center, R the
// median of the stock maps' perimeters (241 on 64 maps, 23.1 cells). An Upgrades row whose item is a unit
// (Mobile) is no longer marked done when the player holds that item's prerequisite: an MCV provides its own name as a prerequisite,
// and the second-builder rows (the original's "<Side> Dozer - Build Condition") buy an MCV while the first one still stands.

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Generals bots: buy promotions in the order of the original's AIData.ini skill sets for the general the bot picked.")]
	public class GeneralsSkillSetBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Factions this module serves. Other factions are left alone.")]
		public readonly HashSet<string> Factions = new();

		[Desc("Production queue type the promotions are bought in.")]
		public readonly string Queue = "Promotions";

		[Desc("Only items whose names start with one of these are bought by this module.")]
		public readonly string[] ItemPrefixes = { "usa_promotion_", "china_promotion_", "gla_promotion_" };

		[FieldLoader.Require]
		[Desc("Sides in the order they are tested. Each is a prerequisite the player has once that general is picked.")]
		public readonly string[] Sides = { };

		[FieldLoader.Require]
		[Desc("Skill sets. Key is <side>.<number>, value is the promotions in buying order.")]
		public readonly Dictionary<string, string[]> SkillSets = new();

		[Desc("Branch picks and commanders this module picks from, at random among the buildable ones.")]
		public readonly string[] GeneralPicks = { };

		[Desc("Production queue type the general picks are in.")]
		public readonly string GeneralPickQueue = "Research";

		[Desc("Buy the remaining buildable promotions at random once the chosen set has nothing left to buy.")]
		public readonly bool SpendLeftoverPoints = true;

		[Desc("Upgrades bought the way the original's skirmish scripts buy them. Key is <prerequisite>.<number>:",
			"the row applies once the player has that prerequisite (a side or a commander). Value is '<item> if <clause>',",
			"clauses joined by ' | ' (any one true), terms in a clause joined by ' & ' (all true). Terms: 'count a+b >= n'",
			"(own living actors of those types, summed), 'cash >= n' (cash plus stored resources), 'has a+b' (the player has",
			"any of these prerequisites), 'enemyhas a+b' (an enemy player has any of them), 'true'. Comparisons: >=, >, <=, <, ==, !=.",
			"Each row fires once: one StartProduction ('<item> xN' for N of it) on an idle queue that can build the item, so cost, time and",
			"prerequisites are a human's.")]
		public readonly Dictionary<string, string> Upgrades = new();

		[Desc("Step 6: units kept alive the way the original's skirmish teams are rebuilt. Key is <prerequisite>.<name>, as Upgrades.",
			"Value is '<item>[+<item>...] <N> if <clause>': on every pass, while the clause holds and fewer than N of those items are alive",
			"or queued, one of the first buildable item is queued on the least busy queue that can build it. Clauses as Upgrades, plus",
			"'enemyinfantry R <cmp> n' (enemy actors targetable as Infantry, harvesters left out, within R cells of the base center).")]
		public readonly Dictionary<string, string> Keep = new();

		[Desc("Step 5, the original's base expansion. Own buildings counted as supply lines (the original's 'Supply Lines - Buildings').")]
		public readonly HashSet<string> SupplyLineTypes = new();

		[Desc("Enemy buildings counted as supply lines. Empty means SupplyLineTypes.")]
		public readonly HashSet<string> EnemySupplyLineTypes = new();

		[Desc("Supply buildings, in buying order; the first one the player can build is bought.")]
		public readonly string[] ExpandSupplyTypes = { };

		[Desc("Defenses bought with each expansion, the first one the player can build.")]
		public readonly string[] ExpandDefenseTypes = { };

		[Desc("Buildings that mark the base center (command centers).")]
		public readonly HashSet<string> BaseCenterTypes = new();

		[Desc("Enemy buildings that add TechCenterEscalation once (the original's 'Tech Center' list).")]
		public readonly HashSet<string> TechCenterTypes = new();

		[Desc("Enemy buildings that add SuperweaponEscalation once (the original's 'Super Weapons' list).")]
		public readonly HashSet<string> SuperweaponTypes = new();

		[Desc("Per side (usa, china, gla): cash given on each expansion. Missing or 0: none.")]
		public readonly Dictionary<string, int> ExpandCash = new();

		[Desc("Per side: ticks (min,max) before the check is first enabled. Missing: enabled from the start.")]
		public readonly Dictionary<string, int2> ExpandFirstCheck = new();

		[Desc("Per side: Timer-B (min,max ticks) set when the check fires; the check is enabled again when it runs out.")]
		public readonly Dictionary<string, int2> ExpandCheckTimerB = new();

		[Desc("Per side: Timer-C set when the check fires; when it runs out the Expanding flag clears. Missing: no flag.")]
		public readonly Dictionary<string, int2> ExpandCheckTimerC = new();

		[Desc("Per side: Timer-B set by an expansion.")]
		public readonly Dictionary<string, int2> ExpandAfterTimerB = new();

		[Desc("Per side: Timer-C set by an expansion, with the Expanding flag. Missing: the side has no flag.")]
		public readonly Dictionary<string, int2> ExpandAfterTimerC = new();

		[Desc("Ticks between evaluations of the enabled check (the script's delay).")]
		public readonly int ExpandCheckDelay = 210;

		[Desc("First clause: enemy supply lines at least this and own at most ExpandOwnFirst.")]
		public readonly int ExpandEnemyLines = 2;

		[Desc("First expansion clause: the most supply lines of its own the bot may have.")]
		public readonly int ExpandOwnFirst = 1;

		[Desc("Other clauses, one per index: cash at most ExpandCashCeilings, own lines at most ExpandOwnCaps, escalation at least ExpandEscalationFloors.")]
		public readonly int[] ExpandCashCeilings = { 7000, 12000 };

		[Desc("Later expansion clauses, one per index: the most supply lines of its own the bot may have.")]
		public readonly int[] ExpandOwnCaps = { 3, 5 };

		[Desc("Later expansion clauses, one per index: the least escalation points needed.")]
		public readonly int[] ExpandEscalationFloors = { 25, 60 };

		[Desc("Ticks per escalation point (Time Escalation - H: +1 every 10 s).")]
		public readonly int EscalationInterval = 300;

		[Desc("Escalation points added once when an enemy tech center is seen.")]
		public readonly int TechCenterEscalation = 30;

		[Desc("Escalation points added once when an enemy superweapon is seen.")]
		public readonly int SuperweaponEscalation = 50;

		[Desc("Minimum value of a supply source, halved while none qualifies, down to MinSuppliesFloor.")]
		public readonly int MinSupplies = 25000;

		[Desc("Lowest value the minimum for a supply source is halved down to.")]
		public readonly int MinSuppliesFloor = 100;

		[Desc("A source with one of our supply buildings within this many cells of any of its cells is taken (SUPPLY_CENTER_CLOSE_DIST).")]
		public readonly int SupplyCloseCells = 7;

		[Desc("Cells around a source, added to its own radius, where an enemy makes it unsafe (SupplyCenterSafeRadius).")]
		public readonly int SafeCells = 8;

		[Desc("Per side: when the first supply building is bought, as an Upgrades clause (the original's '<Side> Supply Center - H':",
			"USA and China once a power plant stands, GLA once it has 2 workers). Missing: at once.")]
		public readonly Dictionary<string, string> FirstSupplyIf = new();

		[Desc("Minimum value of the source for the first supply building (AI_PLAYER_BUILD_SUPPLY_CENTER 10000 in those scripts).")]
		public readonly int FirstSupplyMinimum = 10000;

		[Desc("Ticks to wait for the new supply building before the expansion's defense is bought anyway.")]
		public readonly int DefenseWait = 9000;

		[Desc("Ticks between passes.")]
		public readonly int Interval = 50;

		[Desc("Write one line per decision to debug.log.")]
		public readonly bool Debug = false;

		public override object Create(ActorInitializer init) { return new GeneralsSkillSetBotModule(init.Self, this); }
	}

	/// <summary>What a bot has seen of its enemies, noted as the engine's own bots treat fog: an enemy counts while this bot can view it.
	/// A building is remembered until its spot is viewed without it, a unit with the tick it was last viewed. Bots tick on the host alone,
	/// so this memory is not synced.</summary>
	public sealed class GeneralsSightings
	{
		public const int LookInterval = 50;
		public const int UnitMemory = 3000;

		public sealed class Sighting
		{
			public Player Owner;
			public ActorInfo Info;
			public Actor Actor;
			public CPos Cell;
			public int Tick;
			public bool Building;

			/// <summary>Whether it showed the Infantry target type when it was viewed. Noted then, never read from the actor later.</summary>
			public bool Infantry;
		}

		readonly World world;
		readonly Player player;
		readonly Dictionary<uint, Sighting> known = new();
		readonly HashSet<ActorInfo> types = new();
		int looked = -1;

		public GeneralsSightings(World world, Player player)
		{
			this.world = world;
			this.player = player;
		}

		public void Look()
		{
			var now = world.WorldTick;
			if (looked >= 0 && now - looked < LookInterval)
				return;

			looked = now;
			foreach (var a in world.Actors)
			{
				if (a.IsDead || !a.IsInWorld || a.Owner.NonCombatant || a.Owner.RelationshipWith(player) != PlayerRelationship.Enemy
					|| !a.Info.HasTraitInfo<IHealthInfo>() || !a.CanBeViewedByPlayer(player))
					continue;

				if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					continue;

				known[a.ActorID] = new Sighting
				{
					Owner = a.Owner,
					Info = a.Info,
					Actor = a,
					Cell = world.Map.CellContaining(a.CenterPosition),
					Tick = now,
					Building = a.Info.HasTraitInfo<BuildingInfo>(),
					Infantry = a.GetEnabledTargetTypes().Contains("Infantry")
				};
				types.Add(a.Info);
			}

			var gone = known.Where(kv => Forget(kv.Value.Building, kv.Value.Tick == now, player.Shroud.IsVisible(kv.Value.Cell), now - kv.Value.Tick))
				.Select(kv => kv.Key).ToList();
			foreach (var id in gone)
				known.Remove(id);
		}

		/// <summary>The enemies remembered now: buildings not seen gone, units viewed lately.</summary>
		public IEnumerable<Sighting> Known => known.Values;

		/// <summary>The enemies viewed within the last age ticks (0: at the last look).</summary>
		public IEnumerable<Sighting> Recent(int age)
		{
			return known.Values.Where(s => looked - s.Tick <= age);
		}

		/// <summary>Whether an enemy has been seen that provides the name, or that needs it to be built (a general's own units show the general).</summary>
		public bool Knows(string name)
		{
			return types.Any(i => Reveals(i.Name, i.TraitInfos<ProvidesPrerequisiteInfo>().Select(p => p.Prerequisite),
				i.TraitInfoOrDefault<BuildableInfo>()?.Prerequisites, name));
		}

		public static bool Reveals(string actor, IEnumerable<string> provides, IEnumerable<string> needs, string name)
		{
			return string.Equals(actor, name, System.StringComparison.OrdinalIgnoreCase)
				|| provides.Any(p => string.Equals(p ?? actor, name, System.StringComparison.OrdinalIgnoreCase))
				|| (needs != null && needs.Any(n => !n.StartsWith('!') && string.Equals(n.TrimStart('~'), name, System.StringComparison.OrdinalIgnoreCase)));
		}

		/// <summary>Whether a remembered enemy is dropped: a building once its spot is viewed without it, a unit once it has not been viewed for a while.</summary>
		public static bool Forget(bool building, bool viewedNow, bool spotVisible, int age)
		{
			return !viewedNow && (building ? spotVisible : age > UnitMemory);
		}

		/// <summary>The enemy infantry among the given sightings within the cells of home, from what was noted when each was viewed:
		/// its cell and its target type then. The actor itself is not asked, so a move or a death out of view changes nothing.</summary>
		public static int InfantryNear(IEnumerable<Sighting> viewed, CPos home, int cells)
		{
			return viewed.Count(s => s.Infantry && (s.Cell - home).LengthSquared <= cells * cells);
		}

		/// <summary>Whether an enemy's public faction (the one the lobby shows; Random stays unknown) is of the side, usa_side and so on.</summary>
		public static bool PublicSide(string publicFaction, string sideName, ISet<string> packFactions)
		{
			var cut = sideName.IndexOf('_');
			return publicFaction != null && cut > 0 && (packFactions.Count == 0 || packFactions.Contains(publicFaction))
				&& publicFaction.StartsWith(sideName[..cut], System.StringComparison.Ordinal);
		}

		/// <summary>One cell of the remembered resources: with sight the live value replaces the memory (0 clears it), without sight the memory stays.</summary>
		public static void RememberOre(Dictionary<CPos, int> memory, CPos cell, bool sight, int liveValue)
		{
			if (!sight)
				return;

			if (liveValue > 0)
				memory[cell] = liveValue;
			else
				memory.Remove(cell);
		}
	}

	public class GeneralsSkillSetBotModule : ConditionalTrait<GeneralsSkillSetBotModuleInfo>, IBotTick, IResolveOrder, ISync
	{
		const string CashOrder = "GeneralsExpandCash";

		readonly World world;
		readonly Player player;
		TechTree techTree;
		PlayerPromotions promotions;
		bool factionServed;
		string side;
		string[] skillSet;
		string skillSetKey;
		int ticks;
		readonly List<UpgradeRow> upgradeRows;
		readonly List<UpgradeRow> keepRows;
		readonly Dictionary<int, int> enemyInfantryNear = new();
		int enemyInfantryTick = -1;
		PlayerResources playerResources;
		Actor playerActor;
		IResourceLayer resourceLayer;
		bool expandReady;
		int expandCheckAt;
		int nextCheckEval;
		int timerC = -1;
		bool expanding;
		int escalationBonus;
		bool techSeen;
		bool superweaponSeen;
		GeneralsSightings sightings;

		[VerifySync]
		int giftsGiven;

		[VerifySync]
		int giftMark;

		// Synced, changed only in ResolveOrder: the actor ids of the supply buildings already paid for. giftMark is their running hash.
		readonly HashSet<uint> giftPaid = new();

		// Host only (bots tick on the host): expansions whose supply building was started and not yet seen standing (the tick of each),
		// the supply buildings already looked at, and the resource value last seen in each cell.
		readonly List<int> giftsOwed = new();
		readonly HashSet<uint> supplySeen = new();
		readonly Dictionary<CPos, int> oreSeen = new();
		bool oreSeeded;
		readonly Dictionary<string, List<List<Term>>> firstSupplyIf;
		Field defenseField;
		CPos? defenseToward;
		int defenseSince;
		string defenseItem;

		sealed class Field
		{
			public readonly List<CPos> Cells = new();
			public CPos Center;
			public int Value;
		}

		sealed class Term
		{
			public string Kind;     // count, cash, has, enemyhas, enemyinfantry, true
			public string[] Names;
			public int Radius;
			public string Cmp;
			public int Value;
		}

		sealed class UpgradeRow
		{
			public string Key;
			public string Prerequisite;
			public string Item;
			public string[] Items;
			public int Count = 1;
			public List<List<Term>> Clauses;
			public bool Done;
		}

		public GeneralsSkillSetBotModule(Actor self, GeneralsSkillSetBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
			sightings = new GeneralsSightings(world, player);
			upgradeRows = info.Upgrades.OrderBy(kv => kv.Key, System.StringComparer.Ordinal).Select(kv => ParseRow(kv.Key, kv.Value)).ToList();
			keepRows = info.Keep.OrderBy(kv => kv.Key, System.StringComparer.Ordinal).Select(kv => ParseKeep(kv.Key, kv.Value)).ToList();
			firstSupplyIf = info.FirstSupplyIf.ToDictionary(kv => kv.Key, kv => ParseRow("FirstSupplyIf " + kv.Key + ".1", "supply if " + kv.Value).Clauses);
		}

		static UpgradeRow ParseRow(string key, string value)
		{
			var dot = key.LastIndexOf('.');
			var at = value.IndexOf(" if ", System.StringComparison.Ordinal);
			if (dot <= 0 || at <= 0)
				throw new System.IO.InvalidDataException($"GeneralsSkillSetBotModule Upgrades {key}: expected '<prerequisite>.<n>: <item> if <clause>'");

			var row = new UpgradeRow { Key = key, Prerequisite = key[..dot], Item = value[..at].Trim(), Clauses = new List<List<Term>>() };
			var x = row.Item.LastIndexOf(" x", System.StringComparison.Ordinal);
			if (x > 0 && int.TryParse(row.Item[(x + 2)..], out var count) && count > 0)
			{
				row.Count = count;
				row.Item = row.Item[..x].Trim();
			}
			foreach (var clause in value[(at + 4)..].Split(" | "))
			{
				var terms = new List<Term>();
				foreach (var raw in clause.Split(" & "))
				{
					var p = raw.Trim().Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
					var t = new Term { Kind = p.Length > 0 ? p[0] : "" };
					if (t.Kind == "true" && p.Length == 1)
						t.Value = 1;
					else if ((t.Kind == "has" || t.Kind == "enemyhas") && p.Length == 2)
						t.Names = p[1].Split('+');
					else if (t.Kind == "count" && p.Length == 4 && int.TryParse(p[3], out var n))
					{
						t.Names = p[1].Split('+');
						t.Cmp = p[2];
						t.Value = n;
					}
					else if (t.Kind == "enemyinfantry" && p.Length == 4 && int.TryParse(p[1], out var r) && r > 0 && int.TryParse(p[3], out var e))
					{
						t.Radius = r;
						t.Cmp = p[2];
						t.Value = e;
					}
					else if (t.Kind == "cash" && p.Length == 3 && int.TryParse(p[2], out var c))
					{
						t.Cmp = p[1];
						t.Value = c;
					}
					else
						throw new System.IO.InvalidDataException($"GeneralsSkillSetBotModule Upgrades {key}: cannot read term '{raw}'");

					if (t.Cmp != null && !new[] { ">=", ">", "<=", "<", "==", "!=" }.Contains(t.Cmp))
						throw new System.IO.InvalidDataException($"GeneralsSkillSetBotModule Upgrades {key}: unknown comparison '{t.Cmp}'");

					terms.Add(t);
				}

				row.Clauses.Add(terms);
			}

			return row;
		}

		static UpgradeRow ParseKeep(string key, string value)
		{
			var row = ParseRow("Keep " + key, value);
			var sp = row.Item.LastIndexOf(' ');
			if (sp <= 0 || !int.TryParse(row.Item[(sp + 1)..], out var n) || n <= 0)
				throw new System.IO.InvalidDataException($"GeneralsSkillSetBotModule Keep {key}: expected '<item>[+<item>...] <N> if <clause>'");

			row.Key = key;
			row.Prerequisite = key[..key.LastIndexOf('.')];
			row.Count = n;
			row.Items = row.Item[..sp].Trim().Split('+');
			row.Item = string.Join("+", row.Items);
			return row;
		}

		static bool Compare(int a, string cmp, int b)
		{
			return cmp switch
			{
				">=" => a >= b,
				">" => a > b,
				"<=" => a <= b,
				"<" => a < b,
				"==" => a == b,
				_ => a != b,
			};
		}

		void TryUpgrades(IBot bot)
		{
			if (upgradeRows.Count == 0 || upgradeRows.All(r => r.Done))
				return;

			Dictionary<string, int> owned = null;
			var cash = playerResources?.GetCashAndResources() ?? 0;
			var busy = new HashSet<ProductionQueue>();
			foreach (var row in upgradeRows)
			{
				// a commander's rows apply to the bot's current general only; side rows (usa_side and so on) to the whole side
				var applies = row.Prerequisite.EndsWith("_side", System.StringComparison.Ordinal)
					? techTree.HasPrerequisites(new[] { row.Prerequisite })
					: row.Prerequisite == side;
				if (row.Done || !applies)
					continue;

				if (!IsUnit(row.Item) && techTree.HasPrerequisites(new[] { row.Item }))
				{
					row.Done = true;
					continue;
				}

				var queue = world.ActorsWithTrait<ProductionQueue>()
					.Where(a => a.Actor.Owner == player && a.Trait.Enabled && !busy.Contains(a.Trait) && !a.Trait.AllQueued().Any())
					.Select(a => a.Trait)
					.FirstOrDefault(q => q.BuildableItems().Any(i => i.Name == row.Item));
				if (queue == null)
					continue;

				owned ??= world.Actors.Where(a => a.Owner == player && !a.IsDead && a.IsInWorld)
					.GroupBy(a => a.Info.Name).ToDictionary(g => g.Key, g => g.Count());

				for (var ci = 0; ci < row.Clauses.Count; ci++)
				{
					var values = new List<string>();
					var ok = EvalClause(row.Clauses[ci], owned, cash, values);
					if (!ok)
						continue;

					row.Done = true;
					busy.Add(queue);
					if (DevLog)
						Log.Write("debug", $"GeneralsUpgrade: tick {world.WorldTick} {player.PlayerName} buys {row.Item} x{row.Count} row {row.Key} clause {ci + 1}: {string.Join(", ", values)}");

					bot.QueueOrder(Order.StartProduction(queue.Actor, row.Item, row.Count));
					break;
				}
			}
		}

		// Decision lines go to debug.log in DEV builds only (CameoDevLogging defines CAMEO_DEV_LOGGING). A public build stays silent,
		// whatever Debug says in the yaml.
#if CAMEO_DEV_LOGGING
		bool DevLog => Info.Debug;
#else
		static bool DevLog => false;
#endif

		void Say(string text)
		{
			if (DevLog)
				Log.Write("debug", $"GeneralsExpand: tick {world.WorldTick} {player.PlayerName} {text}");
		}

		int Ticks(Dictionary<string, int2> table, string prefix, int fallback)
		{
			if (!table.TryGetValue(prefix, out var r))
				return fallback;

			return r.Y > r.X ? world.LocalRandom.Next(r.X, r.Y + 1) : r.X;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			// The cash of PLAYER_GIVE_MONEY, as an order so every client gives it (bots tick on the host only). The amount is read from the rules
			// here, not from the order. The order names one supply building by its actor id (ExtraData); every client checks that building in
			// the synced world and pays once for it. Everything read and written here is synced state, so all clients agree.
			if (order.OrderString != CashOrder || order.Player != self.Owner || !self.Owner.IsBot || IsTraitDisabled || techTree == null)
				return;

			var current = Info.Sides.FirstOrDefault(s => techTree.HasPrerequisites(new[] { s }));
			var built = world.GetActorById(order.ExtraData);
			var earns = built != null && GiftBuilding(!built.IsDead && built.IsInWorld, built.Owner == self.Owner, built.Generation,
				Info.ExpandSupplyTypes.Contains(built.Info.Name));
			var others = world.ActorsHavingTrait<Building>()
				.Count(a => a != built && a.Owner == self.Owner && !a.IsDead && a.IsInWorld && Info.ExpandSupplyTypes.Contains(a.Info.Name));
			var amount = Gift(Info.ExpandCash, current, earns, giftPaid.Contains(order.ExtraData), others);
			if (amount <= 0)
				return;

			giftPaid.Add(order.ExtraData);
			giftsGiven++;
			giftMark = unchecked(giftMark * 31 + (int)order.ExtraData);
			playerResources?.GiveCash(amount);
		}

		/// <summary>Whether a building can earn the expansion cash: it stands, the asking player owns it and has owned it since it was placed
		/// (an actor's generation rises with every change of owner, so a captured building is out), and it is one of ExpandSupplyTypes.</summary>
		public static bool GiftBuilding(bool standing, bool ownedByAsker, int generation, bool expandSupplyType)
		{
			return standing && ownedByAsker && generation == 0 && expandSupplyType;
		}

		/// <summary>The cash one order pays: the side's ExpandCash for a building that earns it and was not paid before, while the player has
		/// another supply building standing. The first supply building is no expansion, so it pays nothing.</summary>
		public static int Gift(Dictionary<string, int> expandCash, string side, bool earns, bool paid, int otherSupply)
		{
			if (side == null || !earns || paid || otherSupply < 1)
				return 0;

			var cut = side.IndexOf('_');
			return cut > 0 && expandCash.TryGetValue(side[..cut], out var amount) ? amount : 0;
		}

		/// <summary>Host side of the cash: one order for each supply building first seen standing while an expansion's cash is owed.
		/// A building seen while nothing is owed, or a captured one, is noted and never asked for.</summary>
		void AskGifts(IBot bot, List<Actor> mine, int now)
		{
			giftsOwed.RemoveAll(t => now - t > Info.DefenseWait);
			foreach (var a in mine.Where(a => Info.ExpandSupplyTypes.Contains(a.Info.Name)).OrderBy(a => a.ActorID))
			{
				if (!supplySeen.Add(a.ActorID) || giftsOwed.Count == 0 || a.Generation != 0)
					continue;

				giftsOwed.RemoveAt(0);
				bot.QueueOrder(new Order(CashOrder, playerActor, false) { ExtraData = a.ActorID });
				Say($"asks the expansion cash for {a.Info.Name} id {a.ActorID}");
			}
		}

		bool Queued(IEnumerable<string> names)
		{
			var set = names.ToHashSet();
			return world.ActorsWithTrait<ProductionQueue>()
				.Any(a => a.Actor.Owner == player && a.Trait.AllQueued().Any(i => set.Contains(i.Item)));
		}

		bool Buy(IBot bot, string[] candidates, Field at, CPos? baseCenter, out string bought)
		{
			bought = null;

			// One refinery per need: the base builder's own order may not show in a queue yet.
			var builder = playerActor.TraitsImplementing<OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA>().FirstOrDefault(b => !b.IsTraitDisabled);
			if (builder != null && candidates.Any(c => Info.ExpandSupplyTypes.Contains(c) && builder.StartOnItsWay(c)))
			{
				Say("skips the supply building: the base builder's order is on its way");
				return false;
			}

			foreach (var name in candidates)
			{
				// One order per building: an item that a queue of this bot already holds was ordered by another module (the base builder) or
				// by an earlier pass, so this module does not start a second one.
				if (!IsUnit(name) && Queued(new[] { name }))
				{
					Say($"skips {name}: already in a queue of this bot");
					return false;
				}

				var queue = world.ActorsWithTrait<ProductionQueue>()
					.Where(a => a.Actor.Owner == player && a.Trait.Enabled && a.Trait.BuildableItems().Any(i => i.Name == name))
					.Select(a => a.Trait)
					.OrderBy(q => q.AllQueued().Count())
					.FirstOrDefault();
				if (queue == null)
					continue;

				if (at != null)
					foreach (var s in playerActor.TraitsImplementing<IBotSuggestRefineryProduction>())
						s.RequestLocation(at.Center, baseCenter ?? at.Center, playerActor);

				var order = Order.StartProduction(queue.Actor, name, 1);
				builder?.NoteOuterRefineryStart(queue, world.Map.Rules.Actors[name], order);
				bot.QueueOrder(order);
				bought = name;
				return true;
			}

			return false;
		}

		/// <summary>Refreshes the remembered resources with what this bot views now. The first pass also takes the cells the game started
		/// explored for it (a human sees those from the start); a cell never seen holds nothing the bot knows of.</summary>
		void LookAtOre()
		{
			if (resourceLayer != null && playerResources != null)
			{
				var values = playerResources.Info.ResourceValues;
				var shroud = player.Shroud;
				foreach (var c in world.Map.AllCells)
				{
					var sight = shroud.IsVisible(c) || (!oreSeeded && shroud.IsExplored(c));
					if (!sight)
						continue;

					var r = resourceLayer.GetResource(c);
					GeneralsSightings.RememberOre(oreSeen, c, true, r.Type != null && values.TryGetValue(r.Type, out var v) ? r.Density * v : 0);
				}
			}

			oreSeeded = true;
		}

		List<Field> ScanFields()
		{
			LookAtOre();
			var cells = oreSeen;
			var seen = new HashSet<CPos>();
			var fields = new List<Field>();
			foreach (var start in cells.Keys)
			{
				if (!seen.Add(start))
					continue;

				var f = new Field();
				var stack = new Stack<CPos>();
				stack.Push(start);
				while (stack.Count > 0)
				{
					var c = stack.Pop();
					f.Cells.Add(c);
					f.Value += cells[c];
					for (var dx = -2; dx <= 2; dx++)
					{
						for (var dy = -2; dy <= 2; dy++)
						{
							var n = new CPos(c.X + dx, c.Y + dy);
							if (cells.ContainsKey(n) && seen.Add(n))
								stack.Push(n);
						}
					}
				}

				var mx = f.Cells.Average(c => c.X);
				var my = f.Cells.Average(c => c.Y);
				f.Center = f.Cells.MinBy(c => (c.X - mx) * (c.X - mx) + (c.Y - my) * (c.Y - my));
				fields.Add(f);
			}

			return fields;
		}

		CPos? BaseCenter(List<Actor> mine)
		{
			var cc = mine.FirstOrDefault(a => Info.BaseCenterTypes.Contains(a.Info.Name)) ?? mine.FirstOrDefault();
			return cc == null ? null : world.Map.CellContaining(cc.CenterPosition);
		}

		CPos? EnemyCenter(CPos home, Player[] enemies)
		{
			// the original's AI enemy: here the enemy whose nearest building is closest to our base; the center of its building bounds
			List<CPos> best = null;
			var bestD = int.MaxValue;
			foreach (var p in enemies)
			{
				var cells = sightings.Known.Where(s => s.Owner == p && s.Building).Select(s => s.Cell).ToList();
				if (cells.Count == 0)
					continue;

				var d = cells.Min(c => (c - home).LengthSquared);
				if (d < bestD)
				{
					bestD = d;
					best = cells;
				}
			}

			if (best == null)
				return null;

			return new CPos((best.Min(c => c.X) + best.Max(c => c.X)) / 2, (best.Min(c => c.Y) + best.Max(c => c.Y)) / 2);
		}

		Field FindSupplySource(List<Actor> mine, Player[] enemies, int start, out int minimum)
		{
			minimum = start;
			var home = BaseCenter(mine);
			if (home == null || resourceLayer == null || playerResources == null)
				return null;

			var fields = ScanFields();
			var enemyCenter = EnemyCenter(home.Value, enemies);
			var ownSupply = mine.Where(a => Info.ExpandSupplyTypes.Contains(a.Info.Name)).Select(a => world.Map.CellContaining(a.CenterPosition)).ToList();
			var close = Info.SupplyCloseCells * Info.SupplyCloseCells;
			do
			{
				Field best = null;
				long bestD = 0;
				foreach (var f in fields)
				{
					if (f.Value < minimum || ownSupply.Any(s => f.Cells.Any(c => (c - s).LengthSquared <= close)))
						continue;

					long d = (f.Center - home.Value).LengthSquared;

					// closer than 60/40 to the enemy than to us: not a candidate (AIPlayer.cpp findSupplyCenter)
					if (enemyCenter != null && d * 4 > (long)(f.Center - enemyCenter.Value).LengthSquared * 6)
						continue;

					if (best == null || d < bestD)
					{
						best = f;
						bestD = d;
					}
				}

				if (best != null)
					return best;

				minimum /= 2;
			}
			while (minimum > Info.MinSuppliesFloor);

			return null;
		}

		bool IsSafe(Field f, Player[] enemies)
		{
			var reach = Info.SafeCells + (int)System.Math.Ceiling(System.Math.Sqrt(f.Cells.Max(c => (c - f.Center).LengthSquared)));
			var center = world.Map.CenterOfCell(f.Center);
			var far = WDist.FromCells(reach).LengthSquared;
			return !sightings.Known.Any(s => (s.Building || world.WorldTick - s.Tick <= 750) && enemies.Contains(s.Owner)
				&& !s.Info.HasTraitInfo<HarvesterInfo>() && !s.Info.HasTraitInfo<HuskInfo>()
				&& (world.Map.CenterOfCell(s.Cell) - center).HorizontalLengthSquared <= far);
		}

		bool EvalClause(List<Term> clause, Dictionary<string, int> owned, int cash, List<string> values)
		{
			foreach (var t in clause)
			{
				var ok = true;
				switch (t.Kind)
				{
					case "true":
						values.Add("true");
						break;
					case "cash":
						ok = Compare(cash, t.Cmp, t.Value);
						values.Add($"cash {cash} ({t.Cmp} {t.Value})");
						break;
					case "count":
						var n = t.Names.Sum(x => owned.TryGetValue(x, out var c) ? c : 0);
						ok = Compare(n, t.Cmp, t.Value);
						values.Add($"count {string.Join("+", t.Names)} {n} ({t.Cmp} {t.Value})");
						break;
					case "has":
						ok = t.Names.Any(x => techTree.HasPrerequisites(new[] { x }));
						values.Add($"has {string.Join("+", t.Names)} {ok}");
						break;
					case "enemyhas":
						ok = t.Names.Any(x => (x.EndsWith("_side", System.StringComparison.Ordinal)
							&& world.Players.Any(p => !p.NonCombatant && p.RelationshipWith(player) == PlayerRelationship.Enemy
								&& GeneralsSightings.PublicSide(p.DisplayFaction?.InternalName, x, Info.Factions)))
							|| sightings.Knows(x));
						values.Add($"enemyhas {string.Join("+", t.Names)} {ok}");
						break;
					case "enemyinfantry":
						var ei = EnemyInfantryNear(t.Radius);
						ok = Compare(ei, t.Cmp, t.Value);
						values.Add($"enemyinfantry {t.Radius} {ei} ({t.Cmp} {t.Value})");
						break;
					default:
						ok = false;
						break;
				}

				if (!ok)
					return false;
			}

			return true;
		}

		bool IsUnit(string name)
		{
			return world.Map.Rules.Actors.TryGetValue(name, out var ai) && ai.HasTraitInfo<MobileInfo>();
		}

		int EnemyInfantryNear(int cells)
		{
			if (enemyInfantryTick != world.WorldTick)
			{
				enemyInfantryNear.Clear();
				enemyInfantryTick = world.WorldTick;
			}

			if (enemyInfantryNear.TryGetValue(cells, out var n))
				return n;

			var mine = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player && !a.IsDead && a.IsInWorld).ToList();
			var home = BaseCenter(mine);
			n = home == null ? 0 : GeneralsSightings.InfantryNear(sightings.Recent(0).Where(s => !s.Info.HasTraitInfo<HarvesterInfo>()), home.Value, cells);
			enemyInfantryNear[cells] = n;
			return n;
		}

		int QueuedCount(string[] names)
		{
			return world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player)
				.Sum(a => a.Trait.AllQueued().Count(i => names.Contains(i.Item)));
		}

		void TryKeep(IBot bot)
		{
			if (keepRows.Count == 0)
				return;

			Dictionary<string, int> owned = null;
			var cash = playerResources?.GetCashAndResources() ?? 0;
			foreach (var row in keepRows)
			{
				var applies = row.Prerequisite.EndsWith("_side", System.StringComparison.Ordinal)
					? techTree.HasPrerequisites(new[] { row.Prerequisite })
					: row.Prerequisite == side;
				if (!applies)
					continue;

				owned ??= world.Actors.Where(a => a.Owner == player && !a.IsDead && a.IsInWorld)
					.GroupBy(a => a.Info.Name).ToDictionary(g => g.Key, g => g.Count());
				var have = row.Items.Sum(x => owned.TryGetValue(x, out var c) ? c : 0);
				var queued = QueuedCount(row.Items);
				if (have + queued >= row.Count)
					continue;

				for (var ci = 0; ci < row.Clauses.Count; ci++)
				{
					var values = new List<string>();
					if (!EvalClause(row.Clauses[ci], owned, cash, values))
						continue;

					if (Buy(bot, row.Items, null, null, out var bought) && DevLog)
						Log.Write("debug", $"GeneralsKeep: tick {world.WorldTick} {player.PlayerName} keeps {bought}: have {have} queued {queued} of {row.Count}, buys one row {row.Key} clause {ci + 1}: {string.Join(", ", values)}");

					break;
				}
			}
		}

		void PlaceDefense(IBot bot)
		{
			// The base builder places any finished item in its queues; this takes the expansion's defense first,
			// at the source between it and the enemy, as the original's buildBySupplies does (AIPlayer.cpp 1850-1880).
			if (defenseItem == null || defenseField == null)
				return;

			var queue = world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player && a.Trait.Enabled)
				.Select(a => a.Trait)
				.FirstOrDefault(q => q.AllQueued().FirstOrDefault() is ProductionItem i && i.Item == defenseItem && i.Done);
			if (queue == null)
				return;

			var ai = world.Map.Rules.Actors[defenseItem];
			var bi = ai.TraitInfoOrDefault<BuildingInfo>();
			var f = defenseField;
			var item = defenseItem;
			defenseItem = null;
			defenseField = null;
			if (bi == null)
				return;

			var radius = (int)System.Math.Ceiling(System.Math.Sqrt(f.Cells.Max(c => (c - f.Center).LengthSquared)));
			var reach = Info.SafeCells + radius;
			var aim = f.Center;
			if (defenseToward != null)
			{
				var v = defenseToward.Value - f.Center;
				var len = System.Math.Sqrt(v.LengthSquared);
				if (len > 0)
					aim = new CPos(f.Center.X + (int)(v.X * (radius + 2) / len), f.Center.Y + (int)(v.Y * (radius + 2) / len));
			}

			var cells = world.Map.FindTilesInCircle(f.Center, reach)
				.Where(c => world.CanPlaceBuilding(c, ai, bi, null) && bi.IsCloseEnoughToBase(world, player, ai, queue.Actor, c)
					&& !bi.Tiles(c).Any(x => resourceLayer.GetResource(x).Type != null))
				.OrderBy(c => (c - aim).LengthSquared)
				.Take(1)
				.ToList();
			if (cells.Count == 0)
			{
				Say($"defense {item} for source at {f.Center}: no legal cell within {reach} cells; the base builder places it");
				return;
			}

			bot.QueueOrder(new Order("PlaceBuilding", playerActor, Target.FromCell(world, cells[0]), false)
			{
				TargetString = item,
				ExtraLocation = new CPos(0, 0),
				ExtraData = queue.Actor.ActorID,
				SuppressVisualFeedback = true
			});
			Say($"places defense {item} at {cells[0]} for source at {f.Center} (toward {defenseToward?.ToString() ?? "no enemy"}, {(cells[0] - f.Center).Length} cells from the source center)");
		}

		void TryExpand(IBot bot)
		{
			if (Info.ExpandSupplyTypes.Length == 0 || side == null || playerResources == null)
				return;

			var prefix = side[..side.IndexOf('_')];
			var now = world.WorldTick;
			var enemies = world.Players.Where(p => !p.NonCombatant && p.RelationshipWith(player) == PlayerRelationship.Enemy).ToArray();
			var mine = world.ActorsHavingTrait<Building>().Where(a => a.Owner == player && !a.IsDead && a.IsInWorld).ToList();
			AskGifts(bot, mine, now);

			// The first supply building ('<Side> Supply Center - H': AI_PLAYER_BUILD_SUPPLY_CENTER with 10000, after a power plant or 2 workers).
			if (!mine.Any(a => Info.ExpandSupplyTypes.Contains(a.Info.Name)) && !Queued(Info.ExpandSupplyTypes))
			{
				var why = "no condition";
				if (firstSupplyIf.TryGetValue(prefix, out var need))
				{
					var owned = world.Actors.Where(a => a.Owner == player && !a.IsDead && a.IsInWorld).GroupBy(a => a.Info.Name).ToDictionary(g => g.Key, g => g.Count());
					why = null;
					foreach (var needClause in need)
					{
						var needValues = new List<string>();
						if (EvalClause(needClause, owned, playerResources.GetCashAndResources(), needValues))
						{
							why = string.Join(", ", needValues);
							break;
						}
					}

					if (why == null)
						return;
				}

				var first = FindSupplySource(mine, enemies, Info.FirstSupplyMinimum, out var firstMin);
				if (Buy(bot, Info.ExpandSupplyTypes, first, BaseCenter(mine), out var firstBought))
					Say($"buys the first supply building {firstBought} ({why}) for source at {first?.Center} value {first?.Value} (minimum {firstMin})");

				return;
			}

			// The expansion's defense, once the new supply building stands by its source (the original builds it at the source).
			if (defenseField != null && defenseItem == null)
			{
				var near = Info.SupplyCloseCells * Info.SupplyCloseCells;
				var standing = mine.Any(a => Info.ExpandSupplyTypes.Contains(a.Info.Name)
					&& defenseField.Cells.Any(c => (c - world.Map.CellContaining(a.CenterPosition)).LengthSquared <= near));
				if (standing || now - defenseSince > Info.DefenseWait)
				{
					if (Buy(bot, Info.ExpandDefenseTypes, null, null, out var d))
					{
						defenseItem = standing ? d : null;
						Say($"buys defense {d} for source at {defenseField.Center}" + (standing ? "" : $" without its supply building after {now - defenseSince} ticks; the base builder places it"));
					}

					if (!standing)
						defenseField = null;
				}
			}

			if (!expandReady)
			{
				expandReady = true;
				expandCheckAt = now + Ticks(Info.ExpandFirstCheck, prefix, 0);
				Say($"side {prefix}: expansion check enabled at tick {expandCheckAt}");
			}

			if (timerC >= 0 && now >= timerC)
			{
				timerC = -1;
				expanding = false;
			}

			if (now < expandCheckAt || now < nextCheckEval)
				return;

			nextCheckEval = now + Info.ExpandCheckDelay;

			if (!techSeen || !superweaponSeen)
			{
				foreach (var a in sightings.Known.Where(s => s.Building && enemies.Contains(s.Owner)).ToList())
				{
					if (!techSeen && Info.TechCenterTypes.Contains(a.Info.Name))
					{
						techSeen = true;
						escalationBonus += Info.TechCenterEscalation;
						Say($"escalation +{Info.TechCenterEscalation}: enemy {a.Owner.PlayerName} has {a.Info.Name}");
					}

					if (!superweaponSeen && Info.SuperweaponTypes.Contains(a.Info.Name))
					{
						superweaponSeen = true;
						escalationBonus += Info.SuperweaponEscalation;
						Say($"escalation +{Info.SuperweaponEscalation}: enemy {a.Owner.PlayerName} has {a.Info.Name}");
					}
				}
			}

			var escalation = now / Info.EscalationInterval + escalationBonus;
			var own = mine.Count(a => Info.SupplyLineTypes.Contains(a.Info.Name));
			var enemyTypes = Info.EnemySupplyLineTypes.Count > 0 ? Info.EnemySupplyLineTypes : Info.SupplyLineTypes;
			var enemyLines = enemies.Select(p => sightings.Known.Count(s => s.Owner == p && s.Building && enemyTypes.Contains(s.Info.Name)))
				.DefaultIfEmpty(0).Max();
			var cash = playerResources.GetCashAndResources();

			var clause = 0;
			if (enemyLines >= Info.ExpandEnemyLines && own <= Info.ExpandOwnFirst)
				clause = 1;
			else
			{
				for (var i = 0; i < Info.ExpandCashCeilings.Length && i < Info.ExpandOwnCaps.Length && i < Info.ExpandEscalationFloors.Length; i++)
				{
					if (cash <= Info.ExpandCashCeilings[i] && own <= Info.ExpandOwnCaps[i] && escalation >= Info.ExpandEscalationFloors[i])
					{
						clause = i + 2;
						break;
					}
				}
			}

			if (clause == 0)
				return;

			// The check is a oneshot: it fires, sets Timer-B (and Timer-C) and is enabled again when Timer-B runs out.
			expandCheckAt = now + Ticks(Info.ExpandCheckTimerB, prefix, Info.ExpandCheckDelay);
			if (Info.ExpandCheckTimerC.ContainsKey(prefix))
				timerC = now + Ticks(Info.ExpandCheckTimerC, prefix, 0);

			var values = $"clause {clause}: enemy lines {enemyLines}, own lines {own}, cash {cash}, escalation {escalation}";
			if (expanding)
			{
				Say($"check fires, {values}; Expanding flag set, no expansion; check again at tick {expandCheckAt}");
				return;
			}

			var source = FindSupplySource(mine, enemies, Info.MinSupplies, out var minimum);
			if (source != null && !IsSafe(source, enemies))
			{
				Say($"check fires, {values}; source at {source.Center} value {source.Value} is not safe; check again at tick {expandCheckAt}");
				return;
			}

			// Safe (or no source at all, which the original also calls safe): the cash, the defense and the supply building.
			// The cash is owed only once the supply building is started, and asked for when that building stands (AskGifts).
			var gift = Info.ExpandCash.TryGetValue(prefix, out var g) ? g : 0;
			var home = BaseCenter(mine);
			string supply = null;
			var defense = "after the supply building";
			if (source != null)
			{
				if (Buy(bot, Info.ExpandSupplyTypes, source, home, out supply) && gift > 0)
					giftsOwed.Add(now);
				else
					gift = 0;

				defenseField = source;
				defenseToward = home == null ? null : EnemyCenter(home.Value, enemies);
				defenseSince = now;
				defenseItem = null;
			}
			else
			{
				gift = 0;
				Buy(bot, Info.ExpandDefenseTypes, null, home, out defense);
			}

			expandCheckAt = now + Ticks(Info.ExpandAfterTimerB, prefix, expandCheckAt - now);
			if (Info.ExpandAfterTimerC.ContainsKey(prefix))
			{
				expanding = true;
				timerC = now + Ticks(Info.ExpandAfterTimerC, prefix, 0);
			}

			Say($"expands, {values}; source {(source == null ? "none" : $"at {source.Center} value {source.Value}")} (minimum {minimum}); "
				+ $"cash +{gift} once the supply building stands; defense {defense ?? "none"}; supply {supply ?? "none"}; check again at tick {expandCheckAt}"
				+ (expanding ? $", Expanding until tick {timerC}" : ""));
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			techTree = self.TraitOrDefault<TechTree>();
			promotions = self.TraitOrDefault<PlayerPromotions>();
			playerResources = self.TraitOrDefault<PlayerResources>();
			playerActor = self;
			resourceLayer = self.World.WorldActor.TraitOrDefault<IResourceLayer>();
			factionServed = Info.Factions.Count == 0 || Info.Factions.Contains(player.Faction.InternalName);
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (IsTraitDisabled || !factionServed || techTree == null || promotions == null)
				return;

			sightings.Look();
			if (!oreSeeded)
				LookAtOre();

			PlaceDefense(bot);

			if (++ticks % Info.Interval != 0)
				return;

			// Lobby faction usa (china, gla) holds usa_normal from the first tick (rules_generals.yaml ProvidesPrerequisite@regular-usa);
			// the general is named in game, which grants <side>_generalchosen (chooser.yaml). So: keep picking until that token is
			// held, and re-read the side every pass (a bot is the Normal general until it names another one).
			if (!techTree.HasPrerequisites(new[] { "usa_generalchosen" }) && !techTree.HasPrerequisites(new[] { "china_generalchosen" })
				&& !techTree.HasPrerequisites(new[] { "gla_generalchosen" }))
				PickGeneral(bot);

			RefreshSide();
			TryUpgrades(bot);
			TryKeep(bot);
			TryExpand(bot);

			if (side == null)
				return;

			if (promotions.Points <= 0)
				return;

			var queue = world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player && a.Trait.Enabled && a.Trait.Info.Type == Info.Queue)
				.Select(a => a.Trait)
				.FirstOrDefault();

			if (queue == null || queue.AllQueued().Any())
				return;

			var buildable = queue.BuildableItems()
				.Select(a => a.Name)
				.Where(n => Info.ItemPrefixes.Any(p => n.StartsWith(p, System.StringComparison.Ordinal)))
				.ToHashSet();

			if (buildable.Count == 0)
				return;

			var pick = skillSet?.FirstOrDefault(buildable.Contains);
			var why = skillSetKey;
			if (pick == null)
			{
				if (!Info.SpendLeftoverPoints)
					return;

				pick = buildable.OrderBy(n => n).ToArray().Random(world.LocalRandom);
				why = "leftover";
			}

			if (DevLog)
				Log.Write("debug", $"GeneralsSkillSet: tick {world.WorldTick} {player.PlayerName} side {side} {why} buys {pick} points {promotions.Points}");

			bot.QueueOrder(Order.StartProduction(queue.Actor, pick, 1));
		}

		void PickGeneral(IBot bot)
		{
			if (Info.GeneralPicks.Length == 0)
				return;

			var queue = world.ActorsWithTrait<ProductionQueue>()
				.Where(a => a.Actor.Owner == player && a.Trait.Enabled && a.Trait.Info.Type == Info.GeneralPickQueue)
				.Select(a => a.Trait)
				.FirstOrDefault();

			if (queue == null || queue.AllQueued().Any(i => Info.GeneralPicks.Contains(i.Item)))
				return;

			var options = queue.BuildableItems().Select(a => a.Name).Where(Info.GeneralPicks.Contains).OrderBy(n => n).ToArray();
			if (options.Length == 0)
				return;

			var pick = options.Random(world.LocalRandom);
			if (DevLog)
				Log.Write("debug", $"GeneralsSkillSet: tick {world.WorldTick} {player.PlayerName} picks {pick} from {string.Join(", ", options)}");

			bot.QueueOrder(Order.StartProduction(queue.Actor, pick, 1));
		}

		void RefreshSide()
		{
			foreach (var s in Info.Sides)
			{
				if (!techTree.HasPrerequisites(new[] { s }))
					continue;

				if (s == side)
					return;

				side = s;
				skillSetKey = null;
				skillSet = null;
				var sets = Info.SkillSets.Keys.Where(k => k.StartsWith(s + ".", System.StringComparison.Ordinal)).OrderBy(k => k).ToArray();
				if (sets.Length > 0)
				{
					skillSetKey = sets.Random(world.LocalRandom);
					skillSet = Info.SkillSets[skillSetKey];
				}

				if (DevLog)
					Log.Write("debug", $"GeneralsSkillSet: tick {world.WorldTick} {player.PlayerName} side {side} set {skillSetKey ?? "none"}: {(skillSet == null ? "" : string.Join(", ", skillSet))}");

				return;
			}
		}
	}
}
