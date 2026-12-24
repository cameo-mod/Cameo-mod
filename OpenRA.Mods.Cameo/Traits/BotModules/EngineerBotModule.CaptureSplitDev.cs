#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Text;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModule
	{
		enum CapturePart { Housekeep, Candidates, Demand, Escort, Rank, FootGate, Handoff, Assign, Eligibility, RouteSearch }

		static readonly string[] CapturePartNames = ["housekeep", "candidate", "demand", "escort", "rank", "foot_gate", "handoff", "assign", "eligibility", "route_search"];
		readonly long[] capturePartTicks = new long[CapturePartNames.Length];
		readonly HashSet<uint> exposureRowTargets = new();
		readonly Queue<(uint Target, int Tick)> exposureRowExpiry = new();
		CapturePart capturePart;
		long capturePartStart;
		int captureDangerBefore;
		int captureSplitRows, captureHandoffRows, captureFootTries, captureFootRefused, captureExposedRefused;
		bool captureSplitOn, captureHandoffOn;
		string captureRunId;
		CaptureEscortDev captureEndedEscort;

		void BeginCaptureSplit()
		{
			if (world.WorldTick <= 10 || !CameoTelemetry.Enabled(world))
				return;

			Array.Clear(capturePartTicks);
			captureFootTries = captureFootRefused = captureExposedRefused = 0;
			captureSplitOn = true;
			capturePart = CapturePart.Housekeep;
			capturePartStart = CaptureClock();
			captureDangerBefore = DangerMissesNow();
			TrackCaptureEscort();
		}

		void SetCapturePart(CapturePart next)
		{
			if (!captureSplitOn)
				return;

			var now = CaptureClock();
			capturePartTicks[(int)capturePart] += now - capturePartStart;
			capturePart = next;
			capturePartStart = now;
		}

		readonly struct CaptureSpan : IDisposable
		{
			readonly EngineerBotModule owner;
			readonly CapturePart previous;

			public CaptureSpan(EngineerBotModule owner, CapturePart next)
			{
				this.owner = owner;
				previous = owner.capturePart;
				owner.SetCapturePart(next);
			}

			public void Dispose() => owner?.SetCapturePart(previous);
		}

		CaptureSpan TimeCapture(CapturePart part) => captureSplitOn ? new CaptureSpan(this, part) : default;

		CaptureEscortDev TrackCaptureEscort()
		{
			if (!captureSplitOn || escort == null)
				return null;

			var trace = CaptureEscortDev.Latest(player);
			if (trace == null || trace.Episode != escort.Episode)
				trace = CaptureEscortDev.Start(player, escort.Episode, escort.Target.ActorID, escort.Target.Location,
					escort.SinceTick + Info.EscortWaitTicks, escort.InitialDefenceValue);

			return trace;
		}

		void EndCaptureSplit()
		{
			if (!captureSplitOn)
				return;

			SetCapturePart(CapturePart.Candidates);
			captureSplitOn = false;
			var ended = captureEndedEscort;
			captureEndedEscort = null;
			var trace = ended ?? (escort != null ? CaptureEscortDev.Latest(player) : null);
			var ticks = 0L;
			foreach (var part in capturePartTicks)
				ticks += part;

			var total = BotVisitPhasesDev.Us(ticks);
			if ((total < 5000 && ended == null) || captureSplitRows >= 400)
				return;

			captureSplitRows++;
			var row = new StringBuilder();
			for (var i = 0; i < CapturePartNames.Length; i++)
				row.Append(' ').Append(CapturePartNames[i]).Append("_us=").Append(BotVisitPhasesDev.Us(capturePartTicks[i]));

			if (trace != null)
				row.Append(" escort_provider=").Append(trace.Episode.ProviderId).Append('/').Append(trace.Episode.ProviderInstance)
					.Append(" escort_episode=").Append(trace.Episode.Sequence).Append(" escort_target=").Append(trace.Target)
					.Append(" escort_cell=").Append(trace.TargetCell).Append(" escort_rally=").Append(trace.Rally)
					.Append(" escort_selection=").Append(trace.Selection).Append(" escort_selection_tick=").Append(trace.SelectedTick)
					.Append(" escort_draftable=").Append(trace.Draftable).Append(" escort_drafted=").Append(trace.Drafted)
					.Append(" escort_walk_back=").Append(trace.WalkBacks).Append(" escort_near_value=").Append(trace.NearValue)
					.Append(" escort_defence=").Append(trace.Defence).Append(" escort_initial_defence=").Append(trace.InitialDefence)
					.Append(" escort_thinned=").Append(trace.Thinned ? 1 : 0).Append(" escort_ready=").Append(trace.Ready ? 1 : 0)
					.Append(" escort_timed_out=").Append(trace.TimedOut ? 1 : 0).Append(" escort_timeout_tick=").Append(trace.TimeoutTick);

			Log.Write("debug", $"ENG-CAPTURE-SPLIT-01 seat={player.InternalName} tick={world.WorldTick} capture_us={total} foot_tries={captureFootTries} foot_refused={captureFootRefused} exposed_refused={captureExposedRefused} danger_misses={DangerMissesNow() - captureDangerBefore}{row}");
		}

		void BeginCaptureHandoff()
		{
			if (!captureSplitOn || captureHandoffRows >= 400)
				return;

			captureRunId = null;
			captureHandoffOn = true;
			BeginDropSplit();
			DropMark(DropPart.Area);
		}

		void EndCaptureHandoff(Actor engineer, Actor target, string pass, int landmass, bool queued, bool constrained,
			ReachMemo previous, int generation, int ownerKey, int availability, int tick)
		{
			if (!captureHandoffOn)
				return;

			CloseDropSplit();
			captureHandoffOn = false;
			captureHandoffRows++;
			var terrain = previous != null && previous.Generation != generation;
			var owner = previous != null && previous.OwnerKey != ownerKey;
			var carrier = previous != null && previous.Availability != availability;
			var beforeRetry = previous != null && tick < previous.RetryTick;
			var reopen = previous == null ? "first" : !beforeRetry ? "wait_over" :
				terrain ? "terrain" : owner ? "owner" : carrier ? "availability" : "unknown";
			var commit = (int)DropPart.Commit;
			var entered = dropPartVisits[commit] > 0;
			var result = queued ? "accepted" : !constrained ? "constraints_unavailable" :
				!entered ? "passenger_claim_refused" : "provider_refused";

			Log.Write("debug", $"ENG-CAPTURE-HANDOFF-01 seat={player.InternalName} tick={tick} pass={pass} engineer_id={engineer.ActorID} target_id={target.ActorID} landmass={landmass} reopen={reopen} before_retry={(beforeRetry ? 1 : 0)} terrain_changed={(terrain ? 1 : 0)} owner_changed={(owner ? 1 : 0)} availability_changed={(carrier ? 1 : 0)} retry_tick={previous?.RetryTick ?? -1} provider_entered={(entered ? 1 : 0)} refusal={result} accepted_run={captureRunId ?? "-"} constraints_us={BotVisitPhasesDev.Us(dropPartTicks[(int)DropPart.Area])} precommit_and_cleanup_us={BotVisitPhasesDev.Us(dropPartTicks[(int)DropPart.Rest])} commit_us={BotVisitPhasesDev.Us(dropPartTicks[commit])} searches={dropPartSearches[commit]} cells={dropPartCells[commit]}");
		}

		bool CaptureExposureRowDue(uint target)
		{
			if (!captureSplitOn)
				return false;

			var now = world.WorldTick;
			while (exposureRowExpiry.TryPeek(out var old) && now - old.Tick >= 1000)
			{
				exposureRowExpiry.Dequeue();
				exposureRowTargets.Remove(old.Target);
			}

			return !exposureRowTargets.Contains(target);
		}

		void RecordCaptureExposureRefusal(Actor capturer, Actor target, int exposed, int limit, int maxDanger)
		{
			var now = world.WorldTick;
			exposureRowTargets.Add(target.ActorID);
			exposureRowExpiry.Enqueue((target.ActorID, now));
			var visible = target.CanBeViewedByPlayer(player);
			var frozen = visible || !RememberOn ? null : player.FrozenActorLayer?.FromID(target.ActorID);
			var knowledge = visible ? "seen" : frozen is { IsValid: true, Hidden: false } ? "remembered" : "unseen";
			Log.Write("debug", $"ENG-CAPTURE-ROUTE-01 seat={player.InternalName} tick={now} engineer_id={capturer.ActorID} target_id={target.ActorID} reason=exposed old_exposed={exposed} limit={limit} max_danger={maxDanger} knowledge={knowledge}");
		}
	}
}
#endif
