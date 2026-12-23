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
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
#if CAMEO_DEV_LOGGING
	// Stable pilot schema v1; numeric values are documented in the forensic registry.
	// No references to the DEV assembly and no retained mutable engine objects.
	public readonly record struct FlightExpansionObservation(int Selected, int ScoredCount, int Hops,
		int First, int Second, int Third, int Commit, int Previous);
	public interface IFlightRecorderSink
	{
		bool FlightEnabled { get; }
		void FlightExpansion(int playerIndex, int tick, FlightExpansionObservation observation);
		void FlightExpansionService(int playerIndex, int tick);
		void FlightRefineryWaitPark(int playerIndex, int tick, int field);
	}
#endif
	[TraitLocation(SystemActors.World)]
	[Desc("Resident boundary for an optional development log sink.")]
	public sealed class CameoLogHubInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new CameoLogHub();
	}

	public sealed class CameoLogHub
#if CAMEO_DEV_LOGGING
		: ITick
#endif
	{
		public ICameoLogSink Sink { get; private set; } = NullCameoLogSink.Instance;
#if CAMEO_DEV_LOGGING
		public IssuerJoinRecorder Join { get; private set; }
		public void StartJoin(World world)
		{
			if (Decisions.Enabled && Join == null)
				Join = new IssuerJoinRecorder(world, Decisions);
		}

		public void EndJoin()
		{
			Join?.Finish();
			Join = null;
		}

		public IFlightRecorderSink Flight => Sink as IFlightRecorderSink;
#endif

		/// <summary>Bind the optional development sink; simulation code only reads its Enabled flag.</summary>
		public void Install(ICameoLogSink sink)
		{
			ArgumentNullException.ThrowIfNull(sink);
			if (Sink != NullCameoLogSink.Instance)
				throw new InvalidOperationException("A development log sink is already installed.");

			Sink = sink;
		}

		/// <summary>BOT-DECISION-LOG-01: the decision sink, separate from the mission/engagement sink. The null sink unless the log runs: the host's Settings checkbox (BotDecisionLogInstaller, every build, installed when the world actor is created) or the DEV arg.</summary>
		public IBotDecisionSink Decisions { get; private set; } = NullBotDecisionSink.Instance;

#if CAMEO_DEV_LOGGING
		// DEV only. Sources registered before the sink is resolved (at WorldLoaded) are held until then: the install replays them and
		// clears the list, and the first tick drops them when no install came. Builds without DEV logging compile this queue out: there the settings sink is installed before any module registers, so nothing needs queueing.
		readonly List<IBotDecisionSource> decisionSources = new();
		bool decisionSinkResolved;
#endif

		public void InstallDecisions(IBotDecisionSink sink)
		{
			ArgumentNullException.ThrowIfNull(sink);
			if (Decisions != NullBotDecisionSink.Instance)
				throw new InvalidOperationException("A bot decision log sink is already installed.");

			Decisions = sink;
#if CAMEO_DEV_LOGGING
			decisionSinkResolved = true;
			foreach (var source in decisionSources)
				sink.Register(source);
			decisionSources.Clear();
#endif
		}

		/// <summary>
		/// Called when no decision sink is installed (the DEV switch is off). Drops the queued sources so the hub holds no module
		/// references; later registrations are then no-ops. Empty in release, where nothing is queued.
		/// </summary>
		public void ReleaseDecisionSources()
		{
#if CAMEO_DEV_LOGGING
			decisionSinkResolved = true;
			decisionSources.Clear();
#endif
		}

#if CAMEO_DEV_LOGGING
		/// <summary>
		/// The first tick runs after every WorldLoaded handler. If no install came by then, release the queue (the release path has no installer).
		/// </summary>
		void ITick.Tick(Actor self)
		{
			if (!decisionSinkResolved)
				ReleaseDecisionSources();
		}
#endif

		/// <summary>
		/// Registers a module with the decision sink. Modules are created before the sink is resolved (at WorldLoaded), so in DEV an
		/// unresolved registration is queued for <see cref="InstallDecisions"/>. After an install it goes straight to the sink, which
		/// writes its switches at once. With the null sink (log off, the default) it is a no-op and nothing is retained.
		/// </summary>
		/// <summary>
		/// BDL-ALL-02: a per-player module registers with its owner. A seat that is not a bot (a human, the neutral and creep players) is
		/// not registered at all, so it writes no switch and no state rows (they were 72% of the rows of the 12-06 1v1 log).
		/// </summary>
		public void RegisterDecisionSource(IBotDecisionSource source, Player owner)
		{
			if (owner != null && !owner.IsBot)
				return;

			RegisterDecisionSource(source);
		}

		public void RegisterDecisionSource(IBotDecisionSource source)
		{
			ArgumentNullException.ThrowIfNull(source);
			if (Decisions != NullBotDecisionSink.Instance)
			{
				Decisions.Register(source);
				return;
			}
#if CAMEO_DEV_LOGGING
			if (!decisionSinkResolved)
				decisionSources.Add(source);
#endif
		}
	}
}
