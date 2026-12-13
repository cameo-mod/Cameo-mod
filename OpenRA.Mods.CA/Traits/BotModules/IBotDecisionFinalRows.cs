#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// A player-actor trait that has last rows for the bot decision log (whole-game counters that a dropped batch must not hide). The log's installer calls it once,
	/// from inside the sink's finish step: after the seats, before the end record, so nothing is written after the file is closed. DEV builds only call it; an
	/// implementation writes nothing in other builds.
	/// </summary>
	public interface IBotDecisionFinalRows
	{
		void WriteFinalRows(IBotDecisionSink sink, int tick);
	}

	public static class BotDecisionFinalRows
	{
		/// <summary>
		/// Every player actor in actor-id order, each trait in trait order. A fault in one trait is logged and skips that trait only: the end of the log must still be
		/// written. Returns the number of traits that were called. Two installers call this, one per sink, and a game has only one of the two sinks: the release-log
		/// installer does not start when the DEV sink's launch argument is set (BotDecisionLogInstaller.ShouldStart), and the DEV sink starts only with it. So a
		/// file gets the final rows once.
		/// </summary>
		public static int Write(World world, IBotDecisionSink sink, int tick)
		{
			if (world == null || sink == null || !sink.Enabled)
				return 0;

			var called = 0;
			foreach (var actor in world.Players.Select(p => p.PlayerActor).Where(a => a != null && !a.Disposed).OrderBy(a => a.ActorID))
				foreach (var rows in actor.TraitsImplementing<IBotDecisionFinalRows>())
				{
					try
					{
						rows.WriteFinalRows(sink, tick);
						called++;
					}
					catch (Exception e)
					{
						Log.Write("debug", $"BOT-DECISION-LOG: final rows of {rows.GetType().Name} failed: {e.GetType().Name}: {e.Message}");
					}
				}

			return called;
		}
	}
}
