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

// L3 read proof (LEARN_READINESS_02_PLAN, Fable 087e1b30; LEARN_COUNCIL step-3 shape: read, value, value_changed, clamp_hit). The whole file is compiled only with
// CAMEO_DEV_LOGGING, so a release build has no note table, and the partial NoteKnobRead call in LearnAllBotModule.cs is removed by the compiler.
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class LearnAllBotModule : IBotLearnShiftedReadNotes
	{
		/// <summary>Bound on distinct knobs noted per seat (the registry holds about 190 rows); further keys only count as overflow. LearnReadFamily counts the unit roll fractions.</summary>
		internal const int ReadNoteKeyCap = 512;

		/// <summary>One knob this seat read through the learned seam. Allocated once per key; later reads overwrite fields and allocate nothing.</summary>
		internal sealed class LearnReadNote
		{
			public int Reads;
			public bool InTable;
			public int FirstPermille;
			public int Permille;
			public bool ValueChanged;
			public int FirstTick;
			public int LastTick;

			// The resolver supplies native bounds and values. A shifted read also carries its configured offset.
			public bool HasResolved;
			public int Prior;
			public int PriorShift;
			public int Min;
			public int Max;
			public int Resolved;
			public bool ResolvedChanged;
			public int ClampHits;
		}

		readonly Dictionary<string, LearnReadNote> readNotes = new(StringComparer.Ordinal);
		int readNoteOverflow;

		// M904-SUMMARY-ROW-01: one knob per listed unit type, read in every pass; one summary row instead of one note per type.
		readonly LearnReadFamily fractionReads = new(LearnReadFamily.FractionPrefix);

		internal IReadOnlyDictionary<string, LearnReadNote> ReadNotes => readNotes;
		internal int ReadNoteOverflow => readNoteOverflow;
		internal LearnReadFamily FractionReads => fractionReads;

		// Called from TryResolvePermille after the enabled and ablation gate, so a note means the bot really read the learned seam.
		partial void NoteKnobRead(string knob, bool inTable, int permille)
		{
			var tick = world.WorldTick;
			if (fractionReads.Absorbs(knob, inTable, permille, tick))
				return;

			if (!readNotes.TryGetValue(knob, out var note))
			{
				if (readNotes.Count >= ReadNoteKeyCap)
				{
					readNoteOverflow++;
					return;
				}

				readNotes[knob] = note = new LearnReadNote { FirstPermille = permille, Permille = permille, FirstTick = tick };
			}
			else if (permille != note.Permille)
				note.ValueChanged = true;

			note.Reads++;
			note.InTable = inTable;
			note.Permille = permille;
			note.LastTick = tick;
		}

		void IBotLearnReadNotes.NoteResolved(string knob, int prior, int min, int max, int value, bool clampHit) =>
			RecordResolved(knob, prior, min, max, value, clampHit, 0);

		void IBotLearnShiftedReadNotes.NoteShiftedResolved(string knob, int prior, int min, int max, int value, bool clampHit, int shift) =>
			RecordResolved(knob, prior, min, max, value, clampHit, shift);

		void RecordResolved(string knob, int prior, int min, int max, int value, bool clampHit, int shift)
		{
			// TryResolvePermille noted the read first; no note = the gate refused (module off or ablated), so nothing was read.
			if (knob == null || !readNotes.TryGetValue(knob, out var note))
				return;

			if (note.HasResolved && value != note.Resolved)
				note.ResolvedChanged = true;

			note.HasResolved = true;
			note.Prior = prior;
			note.PriorShift = shift;
			note.Min = min;
			note.Max = max;
			note.Resolved = value;
			if (clampHit)
				note.ClampHits++;
		}

		/// <summary>
		/// The four scope values of one knob for this seat as of now, plus their combined value. Record-only: the faction context is computed locally (OwnFactionOf, and the public
		/// faction of every enemy of the assigned stance, because the decision list is empty at game over), and no refresh phase or cached decision field is touched. False when the
		/// snapshot holds nothing for the knob.
		/// </summary>
		internal bool TryReadScopes(string knob, out int global, out int own, out int enemyEff, out int style, out int value)
		{
			global = own = enemyEff = LearnAllMath.One;
			style = 0;
			value = LearnAllMath.One;
			var axes = table.Find(Personality(), knob);
			if (axes == null)
				return false;

			var (mainTarget, mainStyle) = ReadMainTarget();
			global = axes.Global;
			own = axes.Own(OwnFactionOf(player));
			enemyEff = axes.EnemyEff(StanceEnemyFactionsOf(world.Players, player, BotFactionView.PublicFactionOf), mainTarget);
			style = mainStyle != null && axes.Style.TryGetValue(mainStyle, out var s) ? s : 0;
			value = LearnAllMath.Resolve(global, own, enemyEff, style);
			return true;
		}

		/// <summary>The knobs the snapshot holds for this seat: its own personality's table plus the global ("any") table that Find falls back to. Sorted, at most ReadNoteKeyCap.</summary>
		internal List<string> SnapshotKnobs()
		{
			var keys = new SortedSet<string>(StringComparer.Ordinal);
			var personality = Personality();
			if (personality != null && table.Personalities.TryGetValue(personality, out var own))
				keys.UnionWith(own.Keys);

			if (table.Personalities.TryGetValue(LearnTable.AnyPersonality, out var any))
				keys.UnionWith(any.Keys);

			var list = new List<string>(Math.Min(keys.Count, ReadNoteKeyCap));
			foreach (var k in keys)
			{
				if (list.Count >= ReadNoteKeyCap)
					break;

				list.Add(k);
			}

			return list;
		}

		internal string ReadProofPersonality => Personality();
	}
}
#endif
