using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AutoDLWatch
{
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

        internal string LoadToken(out string warning)
        {
            warning = null;
            if (!File.Exists(path))
                return "";

            IDictionary<string, object> settings;
            try
            {
                settings = serializer.DeserializeObject(File.ReadAllText(path, Encoding.UTF8))
                    as IDictionary<string, object>;
                if (settings == null)
                    throw new InvalidOperationException();
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException
                    || error is InvalidOperationException || error is ArgumentException))
                    throw;
                warning = "读取本机令牌失败，请重新粘贴。";
                return "";
            }

            object protectedToken;
            if (!settings.TryGetValue("ProtectedToken", out protectedToken) || protectedToken == null)
                return "";

            string encryptedValue = protectedToken as string;
            if (encryptedValue == null)
            {
                warning = "本机保存的令牌无法读取，请重新粘贴。";
                return "";
            }
            if (String.IsNullOrEmpty(encryptedValue))
                return "";

            try
            {
                byte[] encrypted = Convert.FromBase64String(encryptedValue);
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception error)
            {
                if (!(error is FormatException || error is CryptographicException))
                    throw;
                warning = "本机保存的令牌无法读取，请重新粘贴。";
                return "";
            }
        }

        internal void SaveToken(string token)
        {
            string encryptedToken = String.IsNullOrEmpty(token) ? null : Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
            var settings = new Dictionary<string, string> { { "ProtectedToken", encryptedToken } };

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
