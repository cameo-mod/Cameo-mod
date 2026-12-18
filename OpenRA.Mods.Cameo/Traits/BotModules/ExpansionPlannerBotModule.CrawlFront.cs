#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-FRONT-01 F3 (row crawl_front_pace, restraint). The pure rule is CrawlFront. One input of UpdateCrawlSafety: it only decides WHEN the next link may be wanted, never where or what; a refused link
	// waits in the plan (nothing is re-placed to the rear). Read-only on the fog-honest threat memory, the own army and the own defences; at most CrawlFront.MaxSamples route nodes per plan, nothing per tick.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlFrontPace;

		bool CrawlFrontPaceOn => Info.CrawlFrontPace && Info.UseCrawlSafety && !ablateCrawlFrontPace.Off(player, AblationIds.CrawlFrontPace);

		// The gate's clock: the target field it belongs to, the held index of its epoch and the tick of its first refusal. Bounded: three ints.
		int crawlPaceTarget = -1;
		int crawlPaceHeld = int.MinValue;
		int crawlPaceSince = -1;

		// True when the last safety plan refused ONLY for the pace: the refusal is a deliberate wait that decays (the lead grows), not a stall, so the stall clock holds (see UpdateCrawlWant).
		bool crawlFrontPaceRefused;

		// The reading's sample arrays, one fixed length each (the sample bound).
		readonly int[] paceRoute = new int[CrawlFront.MaxSamples];
		readonly int[] paceCover = new int[CrawlFront.MaxSamples];
		readonly int[] paceThreat = new int[CrawlFront.MaxSamples];

		int crawlFrontKnobsTick = int.MinValue;
		int paceLeadCells = 12;
		int paceDecayTicks = 150;
		int paceMinCover = 600;
		int paceGuardPct = 110;

#if CAMEO_DEV_LOGGING
		string crawlFrontLogged;
#endif

		// The four learned knobs of the pace gate, read through the learned-knob seam at most every 250 ticks; without a provider each is its clamped prior.
		void RefreshCrawlFrontKnobs()
		{
			var tick = world.WorldTick;
			if (crawlFrontKnobsTick != int.MinValue && tick >= crawlFrontKnobsTick && tick - crawlFrontKnobsTick < CorridorNodesRefreshTicks)
				return;

			crawlFrontKnobsTick = tick;
			paceLeadCells = RefineryLearn.Resolve(RefineryKnobs, CrawlFront.LeadCellsKnob, CrawlFront.ClampLeadCells(Info.CrawlLeadCells), CrawlFront.MinLeadCells, CrawlFront.MaxLeadCells);
			paceDecayTicks = RefineryLearn.Resolve(RefineryKnobs, CrawlFront.LeadDecayKnob, CrawlFront.ClampLeadDecay(Info.CrawlLeadDecayTicks), CrawlFront.MinLeadDecay, CrawlFront.MaxLeadDecay);
			paceMinCover = RefineryLearn.Resolve(RefineryKnobs, CrawlFront.HeldCoverKnob, CrawlFront.ClampHeldCover(Info.CrawlHeldCoverValue), CrawlFront.MinHeldCover, CrawlFront.MaxHeldCover);
			paceGuardPct = RefineryLearn.Resolve(RefineryKnobs, CrawlFront.HeldGuardKnob, CrawlFront.ClampHeldGuardPct(Info.CrawlHeldGuardPct), CrawlFront.MinHeldGuardPct, CrawlFront.MaxHeldGuardPct);
		}

		void ResetCrawlFrontPace()
		{
			crawlPaceTarget = -1;
			crawlPaceHeld = int.MinValue;
			crawlPaceSince = -1;
		}

		/// <summary>True = the pace gate admits the next link (also when the row is off, there is no route yet, or the head is not known: it fails open). False = wait; <paramref name="reason"/> names the lead.</summary>
		bool CrawlFrontPaceAdmits(List<(CPos Cell, int Value)> guards, List<(CPos Cell, int Value)> defences, out string reason)
		{
			reason = null;
			crawlFrontPaceRefused = false;
			if (!CrawlFrontPaceOn || Target == null || crawlRouteSearch == null || crawlRouteGoal != Target.Value.Index)
			{
				ResetCrawlFrontPace();
				return true;
			}

			var path = crawlRouteSearch.Path;
			var head = Math.Min(crawlRouteBestAttached, path.Count - 1);
			if (head < 0)
			{
				ResetCrawlFrontPace();
				return true;
			}

			RefreshCrawlFrontKnobs();
			if (crawlPaceTarget != Target.Value.Index)
			{
				ResetCrawlFrontPace();
				crawlPaceTarget = Target.Value.Index;
			}

			var nodes = Math.Min(CorridorSampleNodesLearned, CrawlFront.MaxSamples);
			var memory = corridorMemoryTicks; // set by the CorridorSampleNodesLearned read above
			var guardRadiusSq = (long)Info.GuardRadiusCells * Info.GuardRadiusCells;
			var count = 0;
			for (var k = 0; k < nodes; k++)
			{
				var index = CrawlAdmission.SampleIndex(0, head + 1, nodes, k);
				if (index < 0)
					break;

				var node = path[index];
				var army = 0;
				for (var i = 0; i < guards.Count; i++)
					if ((guards[i].Cell - node).LengthSquared <= guardRadiusSq)
						army += guards[i].Value;

				paceRoute[count] = index;
				paceCover[count] = army + FrontCoverValue(node, defences);
				paceThreat[count] = threatProviders.MergedRecentThreatAt(node, memory);
				count++;
			}

			// Route nodes are crawlRouteStride cells apart: the gate counts cells (a held index of -1 sits one node behind the first).
			var stride = Math.Max(1, crawlRouteStride);
			var held = CrawlFront.HeldIndex(paceRoute, paceCover, paceThreat, count, paceMinCover, paceGuardPct);
			var admits = CrawlFront.Admit(head * stride, held < 0 ? -stride : held * stride, ref crawlPaceHeld, ref crawlPaceSince, world.WorldTick, paceLeadCells, paceDecayTicks, out var lead, out var gap);
			CrawlFrontPaceLog(admits, head, held, lead, gap);
			if (admits)
				return true;

			crawlFrontPaceRefused = true;
			reason = $"front lead {gap}>{lead} cells (held node {held}, head node {head})";
			return false;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CrawlFrontPaceLog(bool admits, int head, int held, int lead, int gap)
		{
#if CAMEO_DEV_LOGGING
			var line = (admits ? "admit" : "wait") + ":" + head + ":" + held + ":" + lead;
			if (line == crawlFrontLogged)
				return;

			crawlFrontLogged = line;
			OpenRA.Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-FRONT-01 crawl_front_pace verdict={(admits ? "admit" : "wait")} head_index={head} held_index={held} lead={lead} gap={gap} since={crawlPaceSince} at tick {world.WorldTick}");
#else
			_ = admits;
			_ = head;
			_ = held;
			_ = lead;
			_ = gap;
#endif
		}
	}
}
