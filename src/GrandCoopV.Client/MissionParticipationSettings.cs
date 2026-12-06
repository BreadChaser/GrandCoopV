using System;
using System.IO;
using System.Text;
using GrandCoopV.Core;
using GrandCoopV.Protocol;

namespace GrandCoopV.Client
{
    internal sealed class MissionParticipationSettings
    {
        private readonly string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GrandCoopV", "mission-participation.txt");

        public MissionParticipationMode Preferred { get; private set; }

        public MissionParticipationSettings()
        {
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length <= 32)
                    Preferred = PlayTogetherSessionPolicy.ParsePreference(File.ReadAllText(_path, Encoding.ASCII));
                else Preferred = MissionParticipationMode.PlayTogether;
            }
            catch (Exception ex)
            {
                Preferred = MissionParticipationMode.PlayTogether;
                CoopLog.WarnThrottled("MissionParticipationSettings.Load", ex);
            }
        }

        public void Cycle()
        {
            Preferred = PlayTogetherSessionPolicy.Cycle(Preferred);
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                File.WriteAllText(temporary, PlayTogetherSessionPolicy.PreferenceToken(Preferred), Encoding.ASCII);
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
            }
            catch (Exception ex)
            {
                CoopLog.WarnThrottled("MissionParticipationSettings.Save", ex);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) { CoopLog.WarnThrottled("MissionParticipationSettings.RemoveTemporary", ex); }
            }
        }
    }
}
