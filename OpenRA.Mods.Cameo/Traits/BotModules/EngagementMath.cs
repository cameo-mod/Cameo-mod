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
using System.Security.Cryptography;
using System.Text;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// EL-0 (AI_ARCHITECTURE §12.30, DESIGN §19.13): the PURE half of the engagement log. Nothing here touches the world, a
	// player or an actor, so every rule is unit-tested (EngagementMathTest) and the scoring is mirrored line for line in
	// tools/ai/ai_log_common.py (engagement_score) over the same test vectors. Integer math throughout; the one double is the
	// approach angle, rounded to whole degrees.
	public static class EngagementConstants
	{
		/// <summary>An event joins an open engagement whose centroid is within this many cells.</summary>
		public const int RadiusCells = 10;

		/// <summary>An engagement with no event for this long closes (150 ticks = 6 s at 40 ms).</summary>
		public const int QuietTicks = 150;

		/// <summary>A quiet engagement older than this is checked for "one side has nothing left in radius".</summary>
		public const int SideGoneQuietTicks = 50;

		/// <summary>Below this much value traded (killed + lost), or fewer than two deaths, the engagement is a skirmish.</summary>
		public const int MinValueTraded = 300;
		public const int MinDeaths = 2;

		/// <summary>Own base: an engagement centred this close to an own construction yard is a defend.</summary>
		public const int OwnBaseRadiusCells = 20;

		/// <summary>Seen enemy base: an engagement centred this close to a seen enemy construction yard is an attack.</summary>
		public const int EnemyBaseRadiusCells = 20;

		/// <summary>Own-unit snapshot and ring-buffer sample period (ticks).</summary>
		public const int SampleIntervalTicks = 50;

		/// <summary>Ring depth: 5 samples at 50 ticks reach back 200 ticks, past the 150-tick approach window.</summary>
		public const int RingSamples = 5;
		public const int ApproachWindowTicks = 150;

		public const int PostureIntervalTicks = 250;
		public const int PostureSeenRadiusCells = 40;
		public const int UnderAttackWindowTicks = 500;
		public const int EnemyBaseRefreshTicks = 500;
	}

	/// <summary>The one engagement scoring function (zero-sum trade, play quality against the prediction, objective), in thousandths.</summary>
	public static class EngagementScore
	{
		public const int TradeWeight = 500;
		public const int VsPredictionWeight = 250;
		public const int ObjectiveWeight = 250;

		// C# integer division truncates toward zero; the Python mirror does the same explicitly.
		public static int Trade(long killed, long lost) => (int)(1000L * (killed - lost) / Math.Max(1, killed + lost));

		/// <summary>The trade the Lanchester prediction implies: the value each side was predicted to lose, scored like a real one.</summary>
		public static int PredictedTrade(long ownValue, long enemyValue, int ownSurvivingPermille, int enemySurvivingPermille)
		{
			var predictedLost = ownValue * (1000 - Clamp(ownSurvivingPermille, 0, 1000)) / 1000;
			var predictedKilled = enemyValue * (1000 - Clamp(enemySurvivingPermille, 0, 1000)) / 1000;
			return Trade(predictedKilled, predictedLost);
		}

		public static int VsPrediction(int trade, int predictedTrade) => trade - predictedTrade;

		/// <summary>HP fraction lost, in thousandths of max HP, clamped to 0..1000.</summary>
		public static int HpLost(int hpStart, int hpEnd, int maxHp) =>
			Clamp((int)(1000L * (hpStart - hpEnd) / Math.Max(1, maxHp)), 0, 1000);

		/// <summary>One building: two thirds by the HP fraction lost, one third on death (OpenAI Five's building reward shape).</summary>
		public static int BuildingLoss(int hpLostMilli, bool dead) => (2 * hpLostMilli + (dead ? 1000 : 0)) / 3;

		/// <summary>The value-weighted building loss over every building at stake, in thousandths.</summary>
		public static int BuildingsLoss(IReadOnlyList<(int Value, int HpLostMilli, bool Dead)> buildings)
		{
			long weighted = 0, total = 0;
			foreach (var (value, hpLost, dead) in buildings)
			{
				var weight = Math.Max(1, value);
				weighted += weight * BuildingLoss(hpLost, dead);
				total += weight;
			}

			return (int)(weighted / Math.Max(1, total));
		}

		/// <summary>
		/// defend: own buildings saved (1000 - 2 x own loss); attack: enemy buildings destroyed (2 x enemy loss - 1000); field or
		/// nothing at stake: 0. All in -1000..1000.
		/// </summary>
		public static int Objective(string kind, int ownLossMilli, int enemyLossMilli, bool ownStake, bool enemyStake)
		{
			if (kind == "defend" && ownStake)
				return 1000 - 2 * ownLossMilli;
			if (kind == "attack" && enemyStake)
				return 2 * enemyLossMilli - 1000;
			return 0;
		}

		public static int Total(int trade, int vsPrediction, int objective) =>
			Clamp((TradeWeight * trade + VsPredictionWeight * vsPrediction + ObjectiveWeight * objective) / 1000, -1000, 1000);

		static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
	}

	public static class EngagementGeometry
	{
		public static long Dist2(int x1, int y1, int x2, int y2)
		{
			long dx = x1 - x2, dy = y1 - y2;
			return dx * dx + dy * dy;
		}

		/// <summary>Whole cells, rounded down (integer square root).</summary>
		public static int DistCells(int x1, int y1, int x2, int y2) => (int)Math.Sqrt(Dist2(x1, y1, x2, y2));

		/// <summary>The angle between two vectors in whole degrees (0 = same direction, 180 = opposite); -1 when either has no length.</summary>
		public static int AngleDegrees(long ax, long ay, long bx, long by)
		{
			if ((ax == 0 && ay == 0) || (bx == 0 && by == 0))
				return -1;

			var dot = (double)ax * bx + (double)ay * by;
			var cross = (double)ax * by - (double)ay * bx;
			return (int)Math.Round(Math.Atan2(Math.Abs(cross), dot) * 180.0 / Math.PI);
		}
	}

	/// <summary>
	/// MATCH_LOG_ROWS_01 (DEV log only): the pure rules behind the match-regression log fields. The module fills them only while
	/// the development log sink is on; nothing in a decision reads them.
	/// </summary>
	public static class EngagementDetail
	{
		/// <summary>A turn of the own centroid by more than this is a direction flip.</summary>
		public const int FlipDegrees = 120;

		/// <summary>The two headings of a flip are at most this many ticks apart.</summary>
		public const int FlipWindowTicks = 250;

		/// <summary>The units of a fight must move this many cells, on average, before their heading is read (smaller moves are noise).</summary>
		public const int MoveMinCells = 2;

		public const int CoverIntervalTicks = 1500;

		/// <summary>Own defences and enemy hits within this many cells of an own construction yard belong to that base.</summary>
		public const int CoverRadiusCells = 30;
		public const int Sectors = 8;

		/// <summary>
		/// The side of a base a cell lies on, from the offset base -> cell: 0 east, 1 south-east, 2 south, 3 south-west, 4 west,
		/// 5 north-west, 6 north, 7 north-east (y grows to the south). -1 for the base cell itself.
		/// </summary>
		public static int Sector(int dx, int dy)
		{
			if (dx == 0 && dy == 0)
				return -1;

			return (int)Math.Floor(Math.Atan2(dy, dx) * 4 / Math.PI + 8.5) % Sectors;
		}

		/// <summary>Damage of a killing hit beyond the health the target had left. Never negative. The health left is the last value the bot saw, so the result is an estimate.</summary>
		public static int Overkill(int damage, int hpBefore) => Math.Max(0, damage - Math.Max(0, hpBefore));

		public static int OverkillMilli(long overkill, long dealt) => dealt <= 0 ? 0 : (int)Math.Min(1000, 1000 * overkill / dealt);

		/// <summary>The role of the first own actor hit in a fight.</summary>
		public static string VictimRole(bool harvester, bool defence, bool building, string unitRole) =>
			harvester ? "harvester" : defence ? "defence" : building ? "building" : string.IsNullOrEmpty(unitRole) ? "unclassified" : unitRole;

		/// <summary>Eight numbers as one JSON string, "a,b,c,d,e,f,g,h" (the log's cell style; one awk split reads it).</summary>
		public static string Join(int[] values)
		{
			var b = new StringBuilder();
			for (var i = 0; i < values.Length; i++)
			{
				if (i > 0)
					b.Append(',');
				b.Append(values[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
			}

			return b.ToString();
		}
	}

	/// <summary>
	/// MATCH_LOG_ROWS_01 (DEV log only): how the own units of one fight moved, from the 50-tick samples. Only units present in two
	/// samples in a row count, so a unit that joins, leaves or dies never reads as a move. A flip is a turn of more than FlipDegrees
	/// between two headings at most FlipWindowTicks apart (units cycling back and forth). The pursuit is the farthest the mean
	/// position of those units got from where it started; a lower bound, as moves of under one sample are not seen.
	/// </summary>
	public sealed class EngagementMotion
	{
		readonly Dictionary<uint, (int X, int Y, int Tick)> last = new();
		int lastTick = -1, sampleTick, units, headingTick;
		long sumDx, sumDy, offsetX, offsetY, pendingX, pendingY, headingDx, headingDy;
		bool hasHeading;

		public int DirectionFlips { get; private set; }
		public int PursuitCellsMax { get; private set; }

		/// <summary>Opens one sample; then one Add per own unit in the fight, then End.</summary>
		public void Begin(int tick)
		{
			sampleTick = tick;
			units = 0;
			sumDx = sumDy = 0;
		}

		public void Add(uint id, int x, int y)
		{
			if (last.TryGetValue(id, out var before) && before.Tick == lastTick)
			{
				sumDx += x - before.X;
				sumDy += y - before.Y;
				units++;
			}

			last[id] = (x, y, sampleTick);
		}

		public void End()
		{
			lastTick = sampleTick;
			if (units == 0)
				return;

			// The mean move of the units seen twice, in thousandths of a cell.
			var dx = 1000 * sumDx / units;
			var dy = 1000 * sumDy / units;
			offsetX += dx;
			offsetY += dy;
			var far = (int)(Math.Sqrt((double)offsetX * offsetX + (double)offsetY * offsetY) / 1000);
			if (far > PursuitCellsMax)
				PursuitCellsMax = far;

			pendingX += dx;
			pendingY += dy;
			var min = 1000L * EngagementDetail.MoveMinCells;
			if (pendingX * pendingX + pendingY * pendingY < min * min)
				return;

			if (hasHeading && sampleTick - headingTick <= EngagementDetail.FlipWindowTicks
				&& EngagementGeometry.AngleDegrees(headingDx, headingDy, pendingX, pendingY) > EngagementDetail.FlipDegrees)
				DirectionFlips++;

			hasHeading = true;
			headingDx = pendingX;
			headingDy = pendingY;
			headingTick = sampleTick;
			pendingX = pendingY = 0;
		}
	}

	/// <summary>
	/// MATCH_LOG_ROWS_01 (DEV log only): one own actor with fire ports (bunker, garrisoned building, transport) in a fight. Passengers and
	/// Stationed are the most seen at one sample; Fired holds every stationed passenger seen with a weapon reloading (it shot).
	/// </summary>
	public sealed class EngagementGarrison
	{
		public uint Id;
		public string Name = "";
		public int X, Y;
		public int Passengers, Ports, Stationed;
		public readonly HashSet<uint> Fired = new();
	}

	/// <summary>The last few cells of one unit, one per sample, to read where it was ~150 ticks ago.</summary>
	public sealed class PositionRing
	{
		readonly int[] ticks = new int[EngagementConstants.RingSamples];
		readonly int[] xs = new int[EngagementConstants.RingSamples];
		readonly int[] ys = new int[EngagementConstants.RingSamples];
		int count;
		int head;

		public void Add(int tick, int x, int y)
		{
			ticks[head] = tick;
			xs[head] = x;
			ys[head] = y;
			head = (head + 1) % ticks.Length;
			if (count < ticks.Length)
				count++;
		}

		/// <summary>The newest sample at least `minAge` ticks old, else the oldest sample held; false when empty or only the current sample exists.</summary>
		public bool TryOlder(int nowTick, int minAge, out int x, out int y)
		{
			x = y = 0;
			if (count < 2)
				return false;

			var found = false;
			var bestTick = int.MinValue;
			for (var i = 0; i < count; i++)
			{
				if (nowTick - ticks[i] >= minAge && ticks[i] > bestTick)
				{
					bestTick = ticks[i];
					x = xs[i];
					y = ys[i];
					found = true;
				}
			}

			if (found)
				return true;

			var oldest = int.MaxValue;
			for (var i = 0; i < count; i++)
			{
				if (ticks[i] < oldest && ticks[i] < nowTick)
				{
					oldest = ticks[i];
					x = xs[i];
					y = ys[i];
					found = true;
				}
			}

			return found;
		}
	}

	public sealed class EngagementBuilding
	{
		public bool Own;
		public int Value;
		public int MaxHp;
		public int HpStart;
		public int HpEnd;
		public bool Dead;
	}

	/// <summary>A seen enemy static defence: where it stands and how far it shoots (whole cells), for the tactics block.</summary>
	public readonly record struct EngagementDefence(uint Id, int X, int Y, int RangeCells, int Value);

	/// <summary>What the bot knew about the fight at one moment: only seen state, plus the predictor read of it.</summary>
	public sealed class EngagementSeen
	{
		public int Tick;
		public int OwnCommittedValue, OwnCommittedUnits, OwnDefenceValue, OwnArtilleryValue;
		public int EnemyUnitValue, EnemyUnits, EnemyDefenceValue, EnemyDefenceCount, EnemyArtilleryValue;
		public int PredictedRatioMilli, PredictedOwnSurvivingPermille, PredictedEnemySurvivingPermille;
		public int ArmyDistCells = -1;

		// TIER-1 (TIER1_FITTER_SPEC §2.2): per-type counts of the same state, record-only — the
		// offline fitter maps type names onto stat cells; nothing in-match reads these back.
		public readonly SortedDictionary<string, int> OwnUnitTypes = new(StringComparer.Ordinal);
		public readonly SortedDictionary<string, int> OwnDefenceTypes = new(StringComparer.Ordinal);
		public readonly SortedDictionary<string, int> EnemyUnitTypes = new(StringComparer.Ordinal);
		public readonly SortedDictionary<string, int> EnemyDefenceTypes = new(StringComparer.Ordinal);
	}

	/// <summary>The real unfogged state, offline scoring only (DESIGN §19.13, "truth block, logging only"). Nothing reads it back.</summary>
	public sealed class EngagementTruth
	{
		public int Tick;
		public int EnemyUnitValue, EnemyUnits, EnemyDefenceValue, EnemyDefenceCount;
		public int EnemyLossValue;

		// TIER-1: same composition split as EngagementSeen, for the unfogged enemy side only.
		public readonly SortedDictionary<string, int> UnitTypes = new(StringComparer.Ordinal);
		public readonly SortedDictionary<string, int> DefenceTypes = new(StringComparer.Ordinal);

		// Committed value and one owner actor per enemy faction — the header's enemy_faction /
		// enemy_faction_public resolve from these; offline fields only.
		public readonly SortedDictionary<string, int> FactionValue = new(StringComparer.Ordinal);
		public readonly Dictionary<string, OpenRA.Player> Owners = new(StringComparer.Ordinal);
	}

	/// <summary>One open engagement: the running cluster plus every accumulator the record needs.</summary>
	public sealed class EngagementState
	{
		public int Id;
		public int StartTick;
		public int LastEventTick;
		public int NextSideCheckTick;
		public long SumX, SumY;
		public int EventCount;

		public int OwnHurtEvents, OwnDealtEvents;
		public int FirstOwnHurtTick = -1;
		public int FirstOwnMobileDealtTick = -1;

		public int OwnLostUnitValue, OwnLostUnits, OwnBuildingsLost;
		public int EnemyKilledUnitValue, EnemyKilledUnits;
		public int EnemyKilledDefenceValue, EnemyKilledDefences;
		public int EnemyKilledBuildingValue, EnemyBuildingsKilled;
		public int EnemyKilledHarvesterValue, EnemyHarvestersKilled;

		public readonly SortedDictionary<string, int> LostByRole = new(StringComparer.Ordinal);
		public readonly Dictionary<uint, EngagementBuilding> Buildings = new();
		public readonly List<EngagementDefence> Defences = new();

		public int IntoDefencesValue;
		public int DefenceKilledBeforeDirectEntry = -1;
		public long ApproachDx, ApproachDy;
		public int ApproachUnits;
		public int ArmyDistAtStartCells = -1;

		// MATCH_LOG_ROWS_01 (DEV log only): filled only while the development log sink is on; -1, "" or null = not measured.
		public string VictimRole = "";
		public int OwnHarvesterHurtEvents;
		public int DeployableUnits = -1, DeployedUnits = -1;
		public EngagementMotion Motion;
		public Dictionary<uint, int> TargetHp;
		public long DealtDamage, OverkillDamage;
		public Dictionary<uint, EngagementGarrison> Garrisons;

		public EngagementSeen SeenStart, SeenEnd;
		public EngagementTruth TruthStart, TruthEnd;

		public int CentroidX => (int)(SumX / Math.Max(1, EventCount));
		public int CentroidY => (int)(SumY / Math.Max(1, EventCount));
		public int Deaths => OwnLostUnits + OwnBuildingsLost + EnemyKilledUnits + EnemyKilledDefences + EnemyBuildingsKilled + EnemyHarvestersKilled;
		public int EnemyKilledValue => EnemyKilledUnitValue + EnemyKilledDefenceValue + EnemyKilledBuildingValue + EnemyKilledHarvesterValue;
	}

	/// <summary>Spatial-temporal clustering of combat events into engagements (STARDATA-style battle segmentation).</summary>
	public sealed class EngagementTracker
	{
		readonly int radius2;
		readonly int quietTicks;
		readonly List<EngagementState> open = new();
		int nextId = 1;

		public EngagementTracker(int radiusCells, int quietTicks)
		{
			radius2 = radiusCells * radiusCells;
			this.quietTicks = quietTicks;
		}

		public IReadOnlyList<EngagementState> Open => open;

		/// <summary>The engagement an event at (x, y) belongs to: the nearest open one within the radius of its centroid, else a new one.</summary>
		public EngagementState Locate(int tick, int x, int y, out bool created)
		{
			EngagementState best = null;
			var bestDist = long.MaxValue;
			foreach (var e in open)
			{
				var d = EngagementGeometry.Dist2(x, y, e.CentroidX, e.CentroidY);
				if (d <= radius2 && d < bestDist)
				{
					best = e;
					bestDist = d;
				}
			}

			created = best == null;
			if (created)
			{
				best = new EngagementState { Id = nextId++, StartTick = tick, NextSideCheckTick = tick + EngagementConstants.SideGoneQuietTicks };
				open.Add(best);
			}

			best.SumX += x;
			best.SumY += y;
			best.EventCount++;
			best.LastEventTick = tick;
			return best;
		}

		/// <summary>Removes and returns every engagement quiet for QuietTicks.</summary>
		public List<EngagementState> CollectQuiet(int tick)
		{
			List<EngagementState> closed = null;
			for (var i = open.Count - 1; i >= 0; i--)
			{
				if (tick - open[i].LastEventTick < quietTicks)
					continue;

				closed ??= new List<EngagementState>();
				closed.Add(open[i]);
				open.RemoveAt(i);
			}

			closed?.Reverse();
			return closed ?? new List<EngagementState>();
		}

		public void Close(EngagementState state) => open.Remove(state);

		public List<EngagementState> CloseAll()
		{
			var all = new List<EngagementState>(open);
			open.Clear();
			return all;
		}
	}

	/// <summary>
	/// PRIORS-CARRY (SPEC_2026-10-04): the additive `balance` block on engagement records — a fingerprint of the
	/// rules version plus the resolved Versus percent of every delivery-tag x armour-class cell the fight touched,
	/// keyed `Tag|Armor`, so the offline fitter (fit_engagement_priors.record_balance_stats) can price each log
	/// with the stats it was produced under. Pure helpers; the world-side gathering lives in EngagementLogBotModule.
	/// </summary>
	public static class EngagementBalance
	{
		/// <summary>Deterministic fingerprint over the caller-supplied provenance parts (mod identity, rule file digests, map).</summary>
		public static string Fingerprint(IEnumerable<string> parts)
		{
			var sb = new StringBuilder();
			foreach (var p in parts)
				sb.Append(p).Append('\n');

			return "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
		}

		/// <summary>weapon name (lowercase) -> the weapon's `Warhead@<tag>` children in order, exactly as WeaponInfo.LoadWarheads iterates them.</summary>
		public static Dictionary<string, List<(string Tag, string Type)>> WarheadTable(IReadOnlyList<MiniYamlNode> weaponNodes)
		{
			var table = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
			foreach (var weapon in weaponNodes)
			{
				var refs = new List<(string, string)>();
				foreach (var child in weapon.Value?.Nodes ?? [])
				{
					if (child.Key == null || !child.Key.StartsWith("Warhead", StringComparison.Ordinal))
						continue;

					var at = child.Key.IndexOf('@');
					refs.Add((at >= 0 ? child.Key[(at + 1)..] : "", child.Value.Value ?? ""));
				}

				table[weapon.Key.ToLowerInvariant()] = refs;
			}

			return table;
		}

		/// <summary>
		/// The `Warhead@<tag>` suffix behind `Warheads[warheadIndex]`: zips the yaml children against the loaded
		/// objects; a node whose type produced no object (LoadWarheads skips null) consumes no array slot.
		/// "" when the index can't be traced back to a tagged node.
		/// </summary>
		public static string WarheadTag(IReadOnlyList<(string Tag, string Type)> refs, IReadOnlyList<string> warheadTypeNames, int warheadIndex)
		{
			var wi = 0;
			foreach (var (tag, type) in refs)
			{
				if (wi >= warheadTypeNames.Count)
					break;
				if (warheadTypeNames[wi] != type + "Warhead")
					continue;
				if (wi == warheadIndex)
					return tag;
				wi++;
			}

			return "";
		}

		/// <summary>
		/// Every delivery-tag x armour-class cell one direction of the fight touched, keyed `Tag|Armor` and
		/// valued by the resolved Versus percent (an armour absent from the table is the engine's 100).
		/// </summary>
		public static void AddCells(SortedDictionary<string, int> cells,
			IEnumerable<IReadOnlyList<(string Tag, IReadOnlyDictionary<string, int> Versus)>> attackerTypes,
			IEnumerable<string> defenderArmours)
		{
			foreach (var weapons in attackerTypes)
			foreach (var (tag, versus) in weapons)
			{
				if (tag.Length == 0)
					continue;
				foreach (var armour in defenderArmours)
					cells[tag + "|" + armour] = versus.GetValueOrDefault(armour, 100);
			}
		}
	}
}
