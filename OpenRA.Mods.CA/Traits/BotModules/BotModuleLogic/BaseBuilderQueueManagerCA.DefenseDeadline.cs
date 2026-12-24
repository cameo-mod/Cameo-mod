using System;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// One weak key per ProductionItem. Shared by managers serving the same queue.
	// Neither an observer's episode nor BASE-06's resettable hold is a gameplay clock.
	internal sealed class DefenseDeadline
	{
		int lastProducing = -1;
		public int Ready { get; private set; } = -1;
		public int Duration { get; private set; }
		public int LastVisit = -1;
		public int ClosedAt = -1;
		public int Cursor;
		public int Grant;
		public CPos Anchor;
		public DefenseSiteKind Kind;
		public CPos? Rejected;
		public bool Spent { get; private set; }

		public void Observe(bool done, int now, int duration)
		{
			if (Ready >= 0)
				return;

			if (!done)
			{
				lastProducing = now;
				return;
			}

			// A gap can only shorten the hold. A restored or first-seen READY
			// item has unknown history and cannot receive another waiting grant.
			Ready = lastProducing < 0 ? now : Math.Min(now, lastProducing + 1);
			Duration = Math.Max(0, duration);
			Spent = lastProducing < 0 || Duration == 0;
		}

		public bool CanWait(int now) => !Spent && Ready >= 0 && now - Ready < Duration;

		public bool TakeFinal(int now)
		{
			if (Spent || CanWait(now) || !Rejected.HasValue)
				return false;

			Spent = true;
			return true;
		}

		public bool Cooling(int now) => ClosedAt >= 0 && (Duration == 0 || now - ClosedAt < Duration);
	}

	public partial class BaseBuilderBotModuleCA
	{
		IBotDefensePlacementAdvisor[] defenseAdvisors;
		ConditionalWeakTable<ProductionItem, DefenseDeadline> defenseDeadlines;

		internal IBotSiteDefenseAdvisor ActiveLocalAdvisor()
		{
			defenseAdvisors ??= player.PlayerActor.TraitsImplementing<IBotDefensePlacementAdvisor>().ToArray();
			foreach (var advisor in defenseAdvisors)
				if (advisor.IsActive)
					return advisor is IBotSiteDefenseAdvisor { UseLocalSites: true } local ? local : null;

			return null;
		}

		internal DefenseDeadline ObserveDefenseHead(ProductionItem item)
		{
			defenseDeadlines ??= new();
			var state = defenseDeadlines.GetValue(item, static _ => new DefenseDeadline());
			state.Observe(item.Done, world.WorldTick, Info.ReadyWatchdogTicks);
			return state;
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		CPos? rejectedLocalSite;

		bool LocalDefenseWait(ProductionQueue queue, ProductionItem item, ActorInfo actor, bool distance,
			DefenseSiteKind kind, CPos anchor, out CPos? result)
		{
			result = null;
			var state = baseBuilder.ObserveDefenseHead(item);
			var now = world.WorldTick;
			if (state.LastVisit == now)
				return state.Rejected.HasValue && state.CanWait(now);

			state.LastVisit = now;
			var sameLane = state.Kind == kind && state.Anchor == anchor;
			var stillBlocked = state.Rejected is CPos prior && sameLane &&
				BaseBuilderBotModuleCA.CrawlFootprintBlocked(defenseProvider?.CrawlPlannedFootprintCells,
					actor.TraitInfoOrDefault<BuildingInfo>(), prior);
			if (state.Cooling(now) && stillBlocked)
			{
				defenseCrawlRejected = true;
				return false;
			}

			state.Grant++;
			if (state.ClosedAt >= 0)
			{
				DefenseEvent(queue, item, state, BotQueueTransitionReason.DefRequestReopened, stillBlocked ? "interval" : "site_changed");
				state.ClosedAt = -1;
			}

			if (!sameLane)
			{
				state.Cursor = 0;
				state.Rejected = null;
			}

			state.Kind = kind;
			state.Anchor = anchor;
			var final = stillBlocked && state.TakeFinal(now);
			if (final)
			{
				DefenseEvent(queue, item, state, BotQueueTransitionReason.DefSiteExpiredCrawl);
				DefenseEvent(queue, item, state, BotQueueTransitionReason.DefLaneRetryNext);
			}

			rejectedLocalSite = null;
			result = AdvisedDefenseCell(actor, distance, queue.Actor, anchor, kind, state.Cursor);
			if (result.HasValue)
			{
				state.Rejected = null;
				return false;
			}

			if (rejectedLocalSite.HasValue)
			{
				state.Rejected = rejectedLocalSite;
				state.Cursor++;
				if (state.CanWait(now))
					return true;
			}

			if (final || rejectedLocalSite.HasValue)
			{
				state.ClosedAt = now;
				DefenseEvent(queue, item, state, BotQueueTransitionReason.DefRequestExpiredNoSite);
			}
			else
				state.Rejected = null;

			// A veto never releases the crawl link. Resume normal placement in this grant.
			return false;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void DefenseEvent(ProductionQueue queue, ProductionItem item, DefenseDeadline state,
			BotQueueTransitionReason reason, string cause = "")
		{
#if CAMEO_DEV_LOGGING
			if (!CameoTelemetry.Enabled(world))
				return;

			EmitQueueTransition(queue, queue.Actor, item, item.Item, BuildingType.Defense,
				reason == BotQueueTransitionReason.DefSiteExpiredCrawl ? BotQueueTransitionKind.Held : BotQueueTransitionKind.Resumed, reason);

			placementObservers ??= world.WorldActor.TraitsImplementing<IBotPlacementObserver>().ToArray();
			foreach (var observer in placementObservers)
				if (observer is IBotDefenseDeadlineObserver log)
					log.DefenseDeadlineEvent(player, world.WorldTick, queue.Actor.ActorID, queueEpisodes?.EpisodeOf(item) ?? 0,
						item.Item, reason, state.Kind, state.Anchor, state.Rejected, world.WorldTick - state.Ready,
						state.Grant, state.Cursor, cause);
#endif
		}
	}

#if CAMEO_DEV_LOGGING
	public interface IBotDefenseDeadlineObserver
	{
		void DefenseDeadlineEvent(Player owner, int tick, uint producer, uint episode, string item, BotQueueTransitionReason reason,
			DefenseSiteKind lane, CPos anchor, CPos? site, int age, int grant, int cursor, string cause);
	}
#endif
}
