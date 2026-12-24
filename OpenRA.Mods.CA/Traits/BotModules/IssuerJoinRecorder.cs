#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// One identity per FIFO insertion. A repeated Order instance can have two live nodes.
	public sealed class IssuerJoinIndex
	{
		readonly Dictionary<object, long> ids;
		readonly int limit;
		long next;

		public IssuerJoinIndex(int capacity)
		{
			limit = capacity;
			ids = new(capacity, ReferenceEqualityComparer.Instance);
		}

		public int Count => ids.Count;
		public long Add(object node) => Restore(node, ++next) ? next : 0;
		public bool Restore(object node, long id) =>
			id > 0 && ids.Count < limit && ids.TryAdd(node, id);
		public long Take(object node) => ids.Remove(node, out var id) ? id : 0;
		public void Clear() => ids.Clear();
	}

	public sealed class IssuerJoinRecorder
	{
		readonly World world;
		readonly IBotDecisionSink sink;
		readonly IssuerJoinIndex ids = new(8192);

		// TEAM-PUSH-SYNC-01: the shared-start orders in the queue (serial -> team order, start tick). Their end is always logged, in one row, whatever the group size and row budget.
		readonly Dictionary<long, (int Seq, int Epoch)> followed = new();
		long lastSerial;
		public long GarrisonId { get; set; } = -1;
		int tick = -1;
		int rows;
		int memory;
		long attempts, issued, refused, evicted, withdrawn, failed, dropped, missing, ordinal;
		internal struct Context
		{
			public SquadCA Squad;
			public string Leash;
			public string Path;
			public double? Ratio;
			public int Threshold;
		}

		Context context;

		public IssuerJoinRecorder(World world, IBotDecisionSink sink)
		{
			this.world = world;
			this.sink = sink;
		}

		internal Context Enter(SquadCA squad)
		{
			var saved = context;
			context = new Context { Squad = squad, Threshold = -1 };
			return saved;
		}

		internal void Exit(Context saved) => context = saved;

		internal void Leash(SquadCA squad, string reason)
		{
			if (context.Squad == squad)
				context.Leash = context.Leash == null ? reason : context.Leash + "|" + reason;
		}

		internal void LeashFallback(SquadCA squad)
		{
			if (context.Squad == squad && context.Leash == null)
				context.Leash = squad.SquadManager.JoinExemption(squad);
		}

		internal void Path(SquadCA squad, string path)
		{
			if (context.Squad == squad)
				context.Path = path;
		}

		internal void Loss(SquadCA squad, double ratio, int threshold)
		{
			if (context.Squad != squad)
				return;

			context.Ratio = ratio;
			context.Threshold = threshold;
		}

		void Refresh()
		{
			if (tick == world.WorldTick)
				return;

			tick = world.WorldTick;
			rows = 128;
			memory = 256;
		}

		public static bool UsableMemory(int providers, int count, int observedTick, int now, int left) =>
			providers == 1 && count > 0 && count <= left && observedTick >= 0 && observedTick == now;

		public static bool Fits(int count, int left) => count > 0 && count <= 64 && count <= left;

		bool FitsBudget(int count)
		{
			Refresh();
			if (!Fits(count, rows))
			{
				dropped++;
				missing += count;
				return false;
			}

			rows -= count;
			return true;
		}

		BotDecisionLine Row(Player p, string stage, long serial) =>
			BotDecisionLine.Begin("decision", world.WorldTick, "issuer_join_v1")
				.Long("ordinal", ++ordinal).Int("seat", Array.IndexOf(world.Players, p))
				.Str("player", p.InternalName).Str("stage", stage).Long("serial", serial);

		public void Contact(Player p, int engagement, int eventTick, uint actor, int generation)
		{
			if (FitsBudget(1))
				sink.Commit(Row(p, "contact", 0).Int("engagement_id", engagement)
					.Int("event_tick", eventTick).Long("member", actor).Int("generation", generation));
		}

		public long Take(object node) => ids.Take(node);

		public void Retry(object node, long serial)
		{
			if (serial != 0 && !ids.Restore(node, serial))
				dropped++;
		}

		public void LogEnqueue(object node, Player p, Order order, string issuer)
		{
			attempts++;
			var serial = ids.Add(node);
			lastSerial = serial;
			if (serial == 0)
			{
				dropped++;
				missing += order.GroupedActors?.Length ?? 1;
				return;
			}

			Write(p, serial, "request", order, issuer, true);
		}

		/// <summary>The order that was just queued is a shared start: log when it leaves the queue, and how.</summary>
		public void FollowLast(int seq, int epoch)
		{
			if (lastSerial != 0)
				followed[lastSerial] = (seq, epoch);
		}

		public void End(Player p, long serial, string stage, Order order, string issuer)
		{
			if (serial != 0 && followed.Remove(serial, out var start))
				sink.Commit(Row(p, "push_start_" + stage, serial).Int("team_seq", start.Seq).Int("epoch_tick", start.Epoch)
					.Int("delay", world.WorldTick - start.Epoch).Int("size", order.GroupedActors?.Length ?? 1));

			if (serial == 0)
			{
				dropped++;
				return;
			}

			switch (stage)
			{
				case "issued": issued++; break;
				case "withdrawn": withdrawn++; break;
				case "evicted": evicted++; break;
				case "commit_failed": failed++; break;
				default: refused++; break;
			}

			Write(p, serial, stage, order, issuer, false);
		}

		void Write(Player p, long serial, string stage, Order order, string issuer, bool request)
		{
			var group = order.GroupedActors;
			var count = group?.Length ?? 1;
			if (!FitsBudget(count))
				return;

			var squad = request && BotIssuer.TypeOf(issuer ?? "") == nameof(SquadManagerBotModuleCA)
				? context.Squad : null;
			var source = request ? IssuerJoinLog.DescribeSource(squad) : "unknown";

			CPos? cell = null;
			long target = -1;
			if (request && order.Target.Type == TargetType.Terrain)
				cell = world.Map.CellContaining(order.Target.CenterPosition);
			else if (request && order.Target.Type == TargetType.Actor)
			{
				var actor = order.Target.Actor;
				if (actor.IsInWorld && !actor.IsDead && actor.CanBeViewedByPlayer(p) && p.Shroud.IsVisible(actor.Location))
				{
					target = actor.ActorID;
					cell = actor.Location;
				}
			}

			var radius = -1;
			long value = -1;
			if (cell.HasValue && squad != null)
				value = squad.SquadManager.JoinMemory(cell.Value, ref memory, out radius);

			for (var i = 0; i < count; i++)
			{
				var actor = group == null ? order.Subject : group[i];
				var line = Row(p, stage, serial).Str("issuer", issuer).Str("order", order.OrderString)
					.Bool("queued", order.Queued).Int("size", count).Int("index", i)
					.Long("member", actor == null ? -1L : actor.ActorID).Int("generation", actor?.Generation ?? -1);
				if (request)
				{
					if (BotIssuer.TypeOf(issuer) == "GarrisonContestBotModule")
						line.Long("garrison_id", GarrisonId);

					line.Str("source", source).Str("path", squad == null ? null : context.Path).Long("target_actor", target)
						.Int("x", cell?.X ?? -1).Int("y", cell?.Y ?? -1)
						.Int("radius", radius).Long("remembered_static", value)
						.Str("leash", squad == null ? "unknown" : context.Leash ?? "not_evaluated")
						.Bool("field", squad?.ProtectAnchorIsField == true);
					if (squad != null && context.Ratio is double ratio)
						line.Long("loss_ratio_bits", BitConverter.DoubleToInt64Bits(ratio))
							.Int("threshold_pct", context.Threshold).Bool("loss", ratio * 100 < context.Threshold);
				}

				sink.Commit(line);
			}
		}

		public void Finish()
		{
			sink.Commit(BotDecisionLine.Begin("end_count", world.WorldTick, "issuer_join_v1")
				.Long("ordinal", ordinal).Long("attempts", attempts).Long("issued", issued)
				.Long("refused", refused).Long("evicted", evicted).Long("withdrawn", withdrawn)
				.Long("commit_failed", failed).Int("pending", ids.Count)
				.Long("drops", dropped).Long("missing_members", missing));
			ids.Clear();
			followed.Clear();
			context = default;
		}
	}

	public partial class SquadManagerBotModuleCA
	{
		internal IssuerJoinRecorder JoinRecorder => decisionHub?.Join;

		internal string JoinExemption(SquadCA squad) =>
			!squad.ProtectAnchor.HasValue ? "no_anchor" :
			allyDefendOpen != null ? "ally_defend" :
			allyAssistOpen != null ? "ally_assist" : "disabled_or_ablated";

		internal long JoinMemory(CPos cell, ref int remaining, out int radius)
		{
			radius = Math.Clamp(Info.TeamLeadEngageScanCells, 2, 30);
			if (!IssuerJoinRecorder.UsableMemory(defenceProviders?.Length ?? 0, rememberedDefences?.Count ?? 0,
				rememberedDefencesTick, World.WorldTick, remaining))
				return -1;

			remaining -= rememberedDefences.Count;
			long total = 0;
			foreach (var defence in rememberedDefences)
			{
				var dx = defence.Cell.X - cell.X;
				var dy = defence.Cell.Y - cell.Y;
				if (dx * dx + dy * dy <= radius * radius)
					total += Math.Max(0, defence.Value);
			}

			return total;
		}
	}
}
#endif
