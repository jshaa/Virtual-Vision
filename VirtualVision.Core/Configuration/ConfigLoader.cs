using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtualVision.Core.Configuration
{
    /// <summary>
    /// Loads config.json next to the executable, or writes a working default on first run.
    /// Callers must resolve the path via AppDomain.CurrentDomain.BaseDirectory (the .NET Framework
    /// equivalent of AppContext.BaseDirectory), which stays correct regardless of how the exe is launched.
    /// </summary>
    public static class ConfigLoader
    {
        private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

        private static JsonSerializerOptions CreateJsonOptions()
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true,
                // Config is meant to be hand-edited by field engineers - keep Korean text readable instead of \uXXXX escapes.
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        public static AppConfig LoadOrCreateDefault(string path)
        {
            if (!File.Exists(path))
            {
                var defaultConfig = CreateDefault();
                Save(path, defaultConfig);
                return defaultConfig;
            }

            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            return config ?? CreateDefault();
        }

        public static void Save(string path, AppConfig config)
        {
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(path, json);
        }

        public static AppConfig CreateDefault()
        {
            var cmd = new EquipmentConfig
            {
                Id = "CMD",
                DisplayName = "CMD (비전-로봇 명령)",
                Mode = EquipmentEndpointMode.Server,
                Port = 30000,
                AutoAppendCrLf = true
            };
            cmd.Macros.Add(new MacroConfig { Name = "피킹 준비", Payload = "PICKING_READY" });
            cmd.Macros.Add(new MacroConfig { Name = "추적 완료", Payload = "TRACKING_DONE" });
            cmd.Macros.Add(new MacroConfig { Name = "배치 완료", Payload = "PLACE_DONE" });
            cmd.Macros.Add(new MacroConfig { Name = "중단", Payload = "ABORT" });

            var hb = new EquipmentConfig
            {
                Id = "HB",
                DisplayName = "HB (하트비트)",
                Mode = EquipmentEndpointMode.Server,
                Port = 30001,
                AutoAppendCrLf = true,
                IsHeartbeatSource = true
            };
            hb.Macros.Add(new MacroConfig { Name = "PONG 응답", Payload = "PONG" });

            var plc = new EquipmentConfig
            {
                Id = "PLC",
                DisplayName = "PLC",
                Mode = EquipmentEndpointMode.Client,
                Host = "127.0.0.1",
                Port = 30002,
                AutoAppendCrLf = true
            };
            plc.Macros.Add(new MacroConfig { Name = "NG 응답", Payload = "NG" });

            var config = new AppConfig();
            config.Equipment.Add(cmd);
            config.Equipment.Add(hb);
            config.Equipment.Add(plc);
            config.Sequence.PrimaryEquipmentId = "CMD";
            return config;
        }
    }
}
