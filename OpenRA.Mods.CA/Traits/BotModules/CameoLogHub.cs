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
	}
}
