#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>The classes the shared own-asset index keeps. One actor may be in several (a refinery is also a building).</summary>
	[Flags]
	public enum OwnAssetClass
	{
		None = 0,
		Building = 1 << 0,
		ConstructionYard = 1 << 1,
		Refinery = 1 << 2,
		Power = 1 << 3,
		Production = 1 << 4,
		Defence = 1 << 5,
		Harvester = 1 << 6,
		Mcv = 1 << 7,
		Combat = 1 << 8,

		// SHARED-INDEX-02 slice 1 (Fable plan review f206c827 point 3): the own units, armed or not, by role.

		/// <summary>Every own actor with a positionable trait (IPositionableInfo: Mobile, Aircraft, Husk, a missile): exactly the own actors that
		/// ActorsHavingTrait&lt;IPositionable&gt; yields while they are in the world. Unarmed units included.</summary>
		Unit = 1 << 9,

		/// <summary>An own actor with Aircraft.</summary>
		Aircraft = 1 << 10,

		/// <summary>An own actor a service building repairs (Repairable).</summary>
		Repairable = 1 << 11,

		/// <summary>An own actor that captures (Captures, the engineer role).</summary>
		Capturer = 1 << 12,

		// SHARED-INDEX-02 slice 1b (Fable census G1 ruling, Option A).

		/// <summary>An own unit out of the world but alive (in a transport, a garrison, a hangar). It holds this class ONLY (its Unit and role classes come back on
		/// its next World.Add), so Unit + Stowed counts every own live unit once, which is what an IPositionable trait walk without an IsInWorld test counts.</summary>
		Stowed = 1 << 13,
	}

	/// <summary>
	/// SHARED-INDEX-01 (BOT-WORLD-MODEL-01 step 2, layer L2): one bot's own actors by class, kept from the world's add and remove events instead of being found by walking
	/// the world in every module. World-free so the tests can drive it. An owner change needs no extra path: the engine removes the actor from the world and adds it back
	/// under its new owner (Actor.ChangeOwnerSync), so the old owner's index gets a remove and the new owner's gets an add.
	/// Every list is in ascending actor-id order, so every client reads them the same way. A list handed out by <see cref="Of"/> is the live list: a reader must not keep
	/// it across ticks and must not add or remove actors while it iterates (bot orders are queued, so a bot tick never does). <see cref="Version"/> changes with every
	/// add and remove; a reader that caches a result derived from the index keys the cache on it. SHARED-INDEX-02 slice 1: <see cref="VersionOf"/> changes only when its
	/// own class list changed, so a cache over buildings is not dirtied by a unit spawn (Fable plan review f206c827 point 6).
	/// </summary>
	public sealed class OwnAssetIndexCore<TItem>
	{
		/// <summary>Number of single-flag classes in <see cref="OwnAssetClass"/>.</summary>
		public const int ClassCount = 14;

		static readonly IReadOnlyList<TItem> Empty = Array.Empty<TItem>();

		readonly Dictionary<uint, OwnAssetClass> classesById = new();
		readonly List<uint>[] ids = new List<uint>[ClassCount];
		readonly List<TItem>[] items = new List<TItem>[ClassCount];
		readonly int[] versions = new int[ClassCount];

		public OwnAssetIndexCore()
		{
			for (var i = 0; i < ClassCount; i++)
			{
				ids[i] = new List<uint>();
				items[i] = new List<TItem>();
			}
		}

		/// <summary>Changes with every add and remove that changed the index.</summary>
		public int Version { get; private set; }

		/// <summary>Number of indexed actors (each counted once, whatever its classes).</summary>
		public int Count => classesById.Count;

		/// <summary>Adds an actor under its classes. An id that is already indexed is replaced (removed first). An actor of no class is not indexed.</summary>
		public void Add(uint id, OwnAssetClass classes, TItem item)
		{
			if (classesById.ContainsKey(id))
				Remove(id);

			if (classes == OwnAssetClass.None)
				return;

			classesById[id] = classes;
			for (var i = 0; i < ClassCount; i++)
			{
				if (((int)classes & (1 << i)) == 0)
					continue;

				var at = ~ids[i].BinarySearch(id);
				ids[i].Insert(at, id);
				items[i].Insert(at, item);
				versions[i]++;
			}

			Version++;
		}

		public bool Remove(uint id)
		{
			if (!classesById.Remove(id, out var classes))
				return false;

			for (var i = 0; i < ClassCount; i++)
			{
				if (((int)classes & (1 << i)) == 0)
					continue;

				var at = ids[i].BinarySearch(id);
				if (at < 0)
					continue;

				ids[i].RemoveAt(at);
				items[i].RemoveAt(at);
				versions[i]++;
			}

			Version++;
			return true;
		}

		public void Clear()
		{
			if (classesById.Count == 0)
				return;

			classesById.Clear();
			for (var i = 0; i < ClassCount; i++)
			{
				if (ids[i].Count > 0)
					versions[i]++;

				ids[i].Clear();
				items[i].Clear();
			}

			Version++;
		}

		/// <summary>
		/// SHARED-INDEX-02 slice 1: changes only when the list of a flagged class changed. Several flags give the sum of their versions (each only grows, so the
		/// sum changes exactly when one of them does: the key for a cache over several classes; Fable S1). None gives 0.
		/// </summary>
		public int VersionOf(OwnAssetClass classes)
		{
			var sum = 0;
			for (var i = 0; i < ClassCount; i++)
				if (((int)classes & (1 << i)) != 0)
					sum += versions[i];

			return sum;
		}

		/// <summary>The classes an actor is indexed under (None when it is not indexed).</summary>
		public OwnAssetClass ClassesOf(uint id) => classesById.TryGetValue(id, out var c) ? c : OwnAssetClass.None;

		/// <summary>The actors of ONE class, in actor-id order. A value with several flags or none gives the empty list.</summary>
		public IReadOnlyList<TItem> Of(OwnAssetClass single)
		{
			var slot = SlotOf(single);
			return slot < 0 ? Empty : items[slot];
		}

		public int CountOf(OwnAssetClass single)
		{
			var slot = SlotOf(single);
			return slot < 0 ? 0 : items[slot].Count;
		}

		/// <summary>
		/// The reconcile check (the test oracle, and the paged safety net of the trait): compares one page of the truth with the index and repairs it. Returns how many
		/// entries were wrong (missing, extra class, missing class). The caller passes the actors it found by its own walk, and <paramref name="gone"/> for the ids it
		/// checked and found dead or no longer its own.
		/// </summary>
		public int Reconcile(IReadOnlyList<(uint Id, OwnAssetClass Classes, TItem Item)> truth, IReadOnlyList<uint> gone)
		{
			var wrong = 0;
			foreach (var (id, classes, item) in truth)
			{
				if (ClassesOf(id) == classes)
					continue;

				wrong++;
				Add(id, classes, item);
			}

			foreach (var id in gone)
				if (Remove(id))
					wrong++;

			return wrong;
		}

		static int SlotOf(OwnAssetClass single)
		{
			var v = (int)single;
			if (v <= 0 || (v & (v - 1)) != 0)
				return -1;

			for (var i = 0; i < ClassCount; i++)
				if (v == 1 << i)
					return i;

			return -1;
		}
	}
}
