#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using System;
using System.Collections.Immutable;
using OpenRA.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("The hum of a toxin, anthrax or radiation pool: a loop while the pool lasts, at most Limit of a group at once, nearest the view first.")]
	public class GeneralsPoolSoundInfo : TraitInfo
	{
		[Desc("Loops of one group share the limit.")]
		public readonly string Group = "pool";

		[Desc("Played once as a new pool starts to be heard.")]
		public readonly ImmutableArray<string> StartSounds = ImmutableArray<string>.Empty;

		[FieldLoader.Require]
		[Desc("One is picked and looped while the pool lasts.")]
		public readonly ImmutableArray<string> LoopSounds = default;

		[Desc("One is played once as a sounding loop reaches the end of its pool.")]
		public readonly ImmutableArray<string> EndSounds = ImmutableArray<string>.Empty;

		[Desc("Loops of this group at once (retail event Limit).")]
		public readonly int Limit = 2;

		[Desc("Volume, 1 is full.")]
		public readonly float Volume = 1f;

		[Desc("Ticks after the pool appears in which the start sound is still played.")]
		public readonly int StartWithin = 15;

		[Desc("Do the sounds play under shroud or fog.")]
		public readonly bool AudibleThroughFog = false;

		[Desc("Ticks this sound actor lasts before it removes itself; 0: it lasts as long as the actor does.")]
		public readonly int Lifetime = 0;

		[Desc("A new one this close to a lasting one of the same group only lengthens that one and is removed: one sound a cloud cluster.")]
		public readonly WDist MergeRange = new(2048);

		[Desc("Test only: log each start and stop of the loop.")]
		public readonly bool Debug = false;

		public override object Create(ActorInitializer init) { return new GeneralsPoolSound(this); }
	}

	// Two halves. The lifetime and the merging read only synced state, so they are the same on every machine. The sound half reads the
	// view, plays clips and uses the cosmetic random; nothing in it changes the game.
	public class GeneralsPoolSound : ITick, ITickRender, INotifyAddedToWorld, INotifyRemovedFromWorld
	{
		readonly GeneralsPoolSoundInfo info;
		readonly GeneralsSoundVoice voice = new();
		ISound loop;
		bool playing;
		bool waited;
		bool merged;
		int remaining;
		int born = -1;
		int tick;
		uint who;

		public GeneralsPoolSound(GeneralsPoolSoundInfo info)
		{
			this.info = info;
			remaining = info.Lifetime;
			voice.Silence = Stop;
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			if (info.Lifetime <= 0)
				return;

			foreach (var other in self.World.ActorsWithTrait<GeneralsPoolSound>())
			{
				if (other.Actor == self || !other.Actor.IsInWorld || !other.Trait.Lasts(info.Group))
					continue;

				if ((other.Actor.CenterPosition - self.CenterPosition).HorizontalLengthSquared > info.MergeRange.LengthSquared)
					continue;

				other.Trait.remaining = Math.Max(other.Trait.remaining, info.Lifetime);
				merged = true;
				tick = self.World.WorldTick;
				who = self.ActorID;
				Note("merged");
				self.Dispose();
				return;
			}
		}

		bool Lasts(string group)
		{
			return !merged && info.Lifetime > 0 && remaining > 0 && info.Group == group;
		}

		void ITick.Tick(Actor self)
		{
			if (info.Lifetime > 0 && !merged && --remaining == 0)
				self.Dispose();
		}

		void Note(string what)
		{
			if (info.Debug)
				Log.Write("debug", "GeneralsPoolSound: tick " + tick + " " + info.Group + " " + who + " " + what);
		}

		void ITickRender.TickRender(WorldRenderer wr, Actor self)
		{
			var world = self.World;
			if (!self.IsInWorld || merged)
				return;

			tick = world.WorldTick;
			who = self.ActorID;
			if (born < 0)
				born = world.WorldTick;

			var pos = self.CenterPosition;
			var limit = GeneralsSoundLimit.Of(world);
			if (!info.AudibleThroughFog && (world.ShroudObscures(pos) || world.FogObscures(pos)))
			{
				limit.Release(info.Group, voice);
				Stop();
				return;
			}

			voice.Distance = (pos - wr.Viewport.CenterPosition).HorizontalLengthSquared;
			if (!limit.Offer(info.Group, info.Limit, world.WorldTick, voice))
			{
				if (!waited)
					Note("waits");

				waited = true;
				return;
			}

			if (playing)
				return;

			playing = true;
			Note("starts");
			loop = Game.Sound.PlayLooped(SoundType.World, info.LoopSounds.Random(Game.CosmeticRandom), pos, info.Volume);
			if (info.StartSounds.Length > 0 && world.WorldTick - born <= info.StartWithin)
				Game.Sound.Play(SoundType.World, info.StartSounds.Random(Game.CosmeticRandom), pos, info.Volume);
		}

		/// <summary>A closing clip is due for a loop that is sounding when its pool is over: no ticks left, or a sound that only follows its actor.</summary>
		public static bool EndDue(bool playing, int remaining, int lifetime)
		{
			return playing && (lifetime <= 0 || remaining <= 0);
		}

		void Stop()
		{
			if (playing)
				Note("stops");

			if (loop != null)
				Game.Sound.StopSound(loop);

			loop = null;
			playing = false;
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			var ending = EndDue(playing, remaining, info.Lifetime);
			GeneralsSoundLimit.Of(self.World).Release(info.Group, voice);
			Stop();

			// sound only: a loop can only be playing where this player sees the pool
			if (ending && info.EndSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.EndSounds.Random(Game.CosmeticRandom), self.CenterPosition, info.Volume);
		}
	}
}
