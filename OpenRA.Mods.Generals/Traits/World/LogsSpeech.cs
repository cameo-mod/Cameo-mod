#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using System.Reflection;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules (A1 proof 4, 2026-11-26; G10 hold B 2026-12-01). Turns on the speech notification log line of the TEST engine",
		"build (an internal note, the hook added by script; the shipped Sound.cs has no hook) while this world exists. The field is set by",
		"reflection; when it is absent (the shipped engine) the trait writes one line 'speech hook absent' to sound.log, and a speech test fails on it.")]
	public class LogsSpeechInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new LogsSpeech(); }
	}

	public class LogsSpeech : INotifyActorDisposing
	{
		static readonly FieldInfo Hook = typeof(Sound).GetField("LogSpeechNotifications", BindingFlags.Public | BindingFlags.Static);

		public LogsSpeech()
		{
			if (Hook == null)
				Log.Write("sound", "speech hook absent");
			else
				Hook.SetValue(null, true);
		}

		void INotifyActorDisposing.Disposing(Actor self) { Hook?.SetValue(null, false); }
	}
}
