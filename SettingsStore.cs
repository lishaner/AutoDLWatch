using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AutoDLWatch
{
    public sealed class AppSettings
    {
        public AppSettings()
        {
            WatchMarket = true;
            Interval = PollBackoff.DefaultSeconds;
            MarketCards = 1;
            InstanceCards = 1;
        }

        public bool WatchMarket { get; set; }
        public bool WatchInstance { get; set; }
        public string Gpu { get; set; }
        public string Region { get; set; }
        public string[] Gpus { get; set; }
        public string[] Regions { get; set; }
        public string InstanceId { get; set; }
        public int MarketCards { get; set; }
        public int InstanceCards { get; set; }
        public int Interval { get; set; }
        public bool SubAccount { get; set; }
        public string ProtectedToken { get; set; }
    }

    internal sealed class SettingsStore
    {
        private readonly string path;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();

        internal SettingsStore()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoDLWatch", "settings.json"))
        {
        }

        internal SettingsStore(string path)
        {
            this.path = path;
        }

        internal AppSettings Load(out string token, out string warning)
        {
            token = "";
            warning = null;
            if (!File.Exists(path))
                return new AppSettings();

            AppSettings settings;
            try
            {
                settings = serializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (settings == null)
                    throw new InvalidOperationException();
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException
                    || error is InvalidOperationException || error is ArgumentException))
                    throw;
                warning = "读取本机设置失败，请重新选择监控条件。";
                return new AppSettings();
            }

            if (String.IsNullOrEmpty(settings.ProtectedToken))
                return settings;

            try
            {
                byte[] encrypted = Convert.FromBase64String(settings.ProtectedToken);
                token = Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception error)
            {
                if (!(error is FormatException || error is CryptographicException))
                    throw;
                warning = "本机保存的令牌无法读取，请重新粘贴。";
            }
            return settings;
        }

        internal void Save(AppSettings settings, string token)
        {
            settings.ProtectedToken = String.IsNullOrEmpty(token) ? null : Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, serializer.Serialize(settings), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
    }
}
