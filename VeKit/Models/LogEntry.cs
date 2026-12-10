using System.Text.Json.Serialization;

namespace VeKit.Models
{
    public class LogEntry
    {
        public string Timestamp { get; set; } = "";
        public string Source { get; set; } = "VeKit";
        public string Message { get; set; } = "";

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public LogLevel Level { get; set; } = LogLevel.Info;

        public string? Exception { get; set; }
        public bool IsDebug { get; set; }
    }
}
