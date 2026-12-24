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

// M904-SUMMARY-ROW-01. The unit builder reads one knob per listed unit type (1,475 of them) in every pass. In game 1 they filled the 512-entry note
// table of every seat, and every other knob first read after that had no row. The family is now counted here and written as one summary row; a type
// gets a row of its own only when the snapshot holds it or its value is not neutral. DEV only: a release build has neither this file nor the call.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The reads of one knob family of one seat. It builds no string and, for a neutral read, allocates nothing.</summary>
	internal sealed class LearnReadFamily
	{
		internal const string FractionPrefix = "ub.roll.fraction.";

		/// <summary>Rows of its own the family may take, half of the note table; the other knobs (about 190) always keep their place.</summary>
		internal const int OwnRowCap = 256;

		readonly string prefix;

		// Only types that were held by the snapshot or not neutral at some read; the value says whether the type got a row of its own.
		readonly Dictionary<string, bool> ownRow = new(StringComparer.Ordinal);
		readonly HashSet<string> inTable = new(StringComparer.Ordinal);
		readonly HashSet<string> differing = new(StringComparer.Ordinal);
		int typesThisPass;

		public LearnReadFamily(string prefix) { this.prefix = prefix; }

		/// <summary>The most reads in one tick. A pass reads each listed type once, so this is the number of types.</summary>
		public int Types { get; private set; }

		/// <summary>The ticks with at least one read of the family.</summary>
		public int Passes { get; private set; }
		public long Reads { get; private set; }
		public int FirstTick { get; private set; }
		public int LastTick { get; private set; }

		/// <summary>The types that were in the snapshot at some read.</summary>
		public int InTableTypes => inTable.Count;

		/// <summary>The types whose value was not neutral (differed from the prior) at some read.</summary>
		public int DifferingTypes => differing.Count;
		public int OwnRows { get; private set; }

		/// <summary>Types that should have had a row of their own but came after OwnRowCap. They still count in the numbers above.</summary>
		public int OwnRowsDropped => ownRow.Count - OwnRows;

		/// <summary>Counts one read. True = the read belongs to the family and needs no row of its own; false = the caller notes it as any other knob.</summary>
		public bool Absorbs(string knob, bool held, int permille, int tick)
		{
			if (!knob.StartsWith(prefix, StringComparison.Ordinal))
				return false;

			if (Passes == 0 || tick != LastTick)
			{
				if (Passes == 0)
					FirstTick = tick;

				Passes++;
				LastTick = tick;
				typesThisPass = 0;
			}

			Reads++;
			typesThisPass++;
			if (typesThisPass > Types)
				Types = typesThisPass;

			var differs = permille != LearnAllMath.One;
			if (held)
				inTable.Add(knob);

			if (differs)
				differing.Add(knob);

			if (!ownRow.TryGetValue(knob, out var row))
			{
				if (!held && !differs)
					return true;

				row = OwnRows < OwnRowCap;
				ownRow[knob] = row;
				if (row)
					OwnRows++;
			}

			return !row;
		}
	}
}
#endif
