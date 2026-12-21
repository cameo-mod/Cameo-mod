#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules. Once, Delay ticks after the world loads, it resolves every speech notification clip of each listed voice variant through the mod's file system",
		"(the same prefix + clip + suffix name the sound code builds, and the same file system it loads from) and writes to debug.log which package served the file, its size and",
		"its MD5, so a run can prove which of two same-named clips wins. It then asks the sound code to play each notification named in Play and logs the result. After RunTicks ticks it quits the game.",
		"It does nothing in any other map.")]
	public class ScriptedEvaResolveInfo : TraitInfo
	{
		[Desc("The notification type: speech (EVA) or sounds.")]
		public readonly string Type = "speech";

		[Desc("The voice variants to resolve (keys of the Prefixes list of audio/notifications.yaml).")]
		public readonly string[] Variants = { "usa", "china", "gla" };

		[Desc("Notification ids to resolve. Empty means every id of the Speech notifications.")]
		public readonly string[] Definitions = Array.Empty<string>();

		[Desc("Notification ids the sound code is also asked to play for each variant (the result is logged).")]
		public readonly string[] Play = Array.Empty<string>();

		[Desc("Actor types whose Passenger traits and Garrison voice clips are logged (a check that GarrisonPassenger replaced Passenger and that the voice set's Garrison clips resolve).")]
		public readonly string[] ActorTypes = Array.Empty<string>();

		[Desc("Pairs 'actor type>target type'. For the first live actor of each type the trait builds the EnterTransport order the player would send and logs the voice phrase each IOrderVoice trait of the actor answers (proof of which phrase plays for a building and for a vehicle).")]
		public readonly string[] VoiceProbes = Array.Empty<string>();

		[Desc("Ticks after the world loads before the resolve runs.")]
		public readonly int Delay = 10;

		[Desc("Quit after this many ticks.")]
		public readonly int RunTicks = 90;

		public override object Create(ActorInitializer init) { return new ScriptedEvaResolve(this); }
	}

	public class ScriptedEvaResolve : ITick
	{
		readonly ScriptedEvaResolveInfo info;
		int ticks;
		bool done;

		public ScriptedEvaResolve(ScriptedEvaResolveInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			var world = self.World;

			if (!done && ticks >= info.Delay)
			{
				done = true;
				Resolve(world);
			}

			if (ticks >= info.RunTicks)
				Game.Exit();
		}

		void Resolve(World world)
		{
			var fs = Game.ModData.DefaultFileSystem;
			var rules = world.Map.Rules;
			if (!rules.Notifications.TryGetValue(info.Type, out var speech))
			{
				Log.Write("debug", "ScriptedEvaResolve: no " + info.Type + " notifications in the ruleset");
				return;
			}

			var pools = speech.NotificationsPools.Value;
			var ids = info.Definitions.Length > 0 ? info.Definitions : pools.Keys.OrderBy(k => k).ToArray();
			var resolved = 0;
			foreach (var variant in info.Variants)
			{
				if (!speech.Prefixes.TryGetValue(variant, out var prefixes))
				{
					Log.Write("debug", "ScriptedEvaResolve: variant " + variant + " has no prefix");
					continue;
				}

				var prefix = prefixes[0];
				foreach (var id in ids)
				{
					if (!pools.TryGetValue(id, out var pool))
					{
						Log.Write("debug", "ScriptedEvaResolve: variant " + variant + " id " + id + " is not a declared notification");
						continue;
					}

					var usePrefix = speech.DisablePrefixes.Contains(id) ? speech.DefaultPrefix : prefix;
					foreach (var clip in pool.Clips)
					{
						var file = usePrefix + clip + speech.DefaultVariant;
						if (fs.TryGetPackageContaining(file, out var package, out var inner))
						{
							using (var s = fs.Open(file))
							using (var md5 = MD5.Create())
							{
								var bytes = new MemoryStream();
								s.CopyTo(bytes);
								var hash = BitConverter.ToString(md5.ComputeHash(bytes.ToArray())).Replace("-", "").ToLowerInvariant();
								Log.Write("debug", "ScriptedEvaResolve: type " + info.Type + " variant " + variant + " id " + id + " file " + file + " package " + package.Name + " size " + bytes.Length + " md5 " + hash);
							}

							resolved++;
						}
						else
							Log.Write("debug", "ScriptedEvaResolve: type " + info.Type + " variant " + variant + " id " + id + " file " + file + " package NONE");
					}
				}
			}

			Log.Write("debug", "ScriptedEvaResolve: resolved " + resolved + " files for " + info.Variants.Length + " variants");

			foreach (var probe in info.VoiceProbes)
			{
				var parts = probe.Split('>');
				var who = parts.Length == 2 ? world.Actors.FirstOrDefault(a => a.Info.Name == parts[0].Trim() && !a.IsDead) : null;
				var what = parts.Length == 2 ? world.Actors.FirstOrDefault(a => a.Info.Name == parts[1].Trim() && !a.IsDead) : null;
				if (who == null || what == null)
				{
					Log.Write("debug", "ScriptedEvaResolve: voice probe " + probe + " found no actor pair");
					continue;
				}

				var order = new Order("EnterTransport", who, Target.FromActor(what), false);
				var phrases = who.TraitsImplementing<IOrderVoice>().Select(v => v.VoicePhraseForOrder(who, order)).Where(p => p != null).ToArray();
				Log.Write("debug", "ScriptedEvaResolve: voice probe " + probe.Trim() + " phrases " + (phrases.Length == 0 ? "none" : string.Join(",", phrases)));
			}

			foreach (var name in info.ActorTypes)
			{
				if (!rules.Actors.TryGetValue(name, out var ai))
				{
					Log.Write("debug", "ScriptedEvaResolve: actor " + name + " is not in the ruleset");
					continue;
				}

				var passengers = ai.TraitInfos<PassengerInfo>().Count();
				var garrisonPassengers = ai.TraitInfos<GarrisonPassengerInfo>().Count();
				var set = ai.TraitInfoOrDefault<VoicedInfo>()?.VoiceSet?.ToLowerInvariant();
				var clips = "no voice set";
				if (set != null && rules.Voices.TryGetValue(set, out var vs))
				{
					clips = vs.VoicePools.Value.TryGetValue("Garrison", out var pool)
						? string.Join(",", pool.Clips.Select(c => c + vs.DefaultVariant + "=" + (fs.TryGetPackageContaining(c + vs.DefaultVariant, out var pk, out _) ? "found" : "MISSING")))
						: "no Garrison phrase";
				}

				Log.Write("debug", "ScriptedEvaResolve: actor " + name + " passengers " + passengers + " garrisonpassengers " + garrisonPassengers + " voiceset " + set + " garrison " + clips);
			}

			foreach (var variant in info.Variants)
			{
				foreach (var id in info.Play)
				{
					try
					{
						var ok = Game.Sound.PlayNotification(rules, null, info.Type, id, variant);
						Log.Write("debug", "ScriptedEvaResolve: PlayNotification type " + info.Type + " variant " + variant + " id " + id + " returned " + ok);
					}
					catch (Exception e)
					{
						Log.Write("debug", "ScriptedEvaResolve: PlayNotification type " + info.Type + " variant " + variant + " id " + id + " threw " + e.GetType().Name + ": " + e.Message);
					}
				}
			}
		}
	}
}
