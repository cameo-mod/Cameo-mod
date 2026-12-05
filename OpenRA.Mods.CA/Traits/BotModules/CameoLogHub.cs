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

	public sealed class CameoLogHub : ITick
	{
		public ICameoLogSink Sink { get; private set; } = NullCameoLogSink.Instance;
#if CAMEO_DEV_LOGGING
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

		/// <summary>BOT-DECISION-LOG-01: the decision sink, separate from the mission/engagement sink. Null in release.</summary>
		public IBotDecisionSink Decisions { get; private set; } = NullBotDecisionSink.Instance;

		// Sources registered before the sink is resolved (at WorldLoaded). Held only until then: the install replays them
		// and clears the list, and the release path drops them. Nothing is retained for the rest of the world's life.
		readonly List<IBotDecisionSource> decisionSources = new();
		bool decisionSinkResolved;

		public void InstallDecisions(IBotDecisionSink sink)
		{
			ArgumentNullException.ThrowIfNull(sink);
			if (Decisions != NullBotDecisionSink.Instance)
				throw new InvalidOperationException("A bot decision log sink is already installed.");

			Decisions = sink;
			decisionSinkResolved = true;
			foreach (var source in decisionSources)
				sink.Register(source);
			decisionSources.Clear();
		}

		/// <summary>
		/// Called when no decision sink is installed (the release path, or the DEV switch is off). Drops the queued sources
		/// so the hub holds no module references; later registrations are then no-ops.
		/// </summary>
		public void ReleaseDecisionSources()
		{
			decisionSinkResolved = true;
			decisionSources.Clear();
		}

		/// <summary>
		/// The release path has no installer, so nothing else calls <see cref="ReleaseDecisionSources"/>. The first tick runs after
		/// every WorldLoaded handler, so by then a DEV install has happened or not: release the queue if it has not.
		/// </summary>
		void ITick.Tick(Actor self)
		{
			if (!decisionSinkResolved)
				ReleaseDecisionSources();
		}

		/// <summary>
		/// Registers a module with the decision sink. Modules are created before the sink is resolved (at WorldLoaded), so an
		/// unresolved registration is queued for <see cref="InstallDecisions"/>. After an install it goes straight to the sink,
		/// which writes its switches at once. With the null sink after release it is a no-op.
		/// </summary>
		public void RegisterDecisionSource(IBotDecisionSource source)
		{
			ArgumentNullException.ThrowIfNull(source);
			if (Decisions != NullBotDecisionSink.Instance)
			{
				Decisions.Register(source);
				return;
			}

			if (!decisionSinkResolved)
				decisionSources.Add(source);
		}
	}
}
