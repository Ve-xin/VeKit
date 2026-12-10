using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Serilog.Events;
using Serilog.Formatting;

namespace VeKit.Services
{
    public sealed class StructuredJsonLineFormatter : ITextFormatter
    {
        private const int MaxReusableBufferCapacity = 16 * 1024;

        [ThreadStatic]
        private static ArrayBufferWriter<byte>? t_buffer;

        private static readonly JsonWriterOptions WriterOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false,
        };

        public void Format(LogEvent logEvent, TextWriter output)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));
            if (output is null) throw new ArgumentNullException(nameof(output));

            var buffer = t_buffer;
            if (buffer is null || buffer.Capacity > MaxReusableBufferCapacity)
            {
                buffer = new ArrayBufferWriter<byte>(256);
                t_buffer = buffer;
            }
            else
            {
                buffer.ResetWrittenCount();
            }

            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("Timestamp", logEvent.Timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"));
                writer.WriteString("Level", ResolveLevel(logEvent));
                writer.WriteString("Source", ReadScalarString(logEvent, "SourceContext") ?? "VeKit");
                writer.WriteString("Message", logEvent.RenderMessage());

                var exceptionText = logEvent.Exception?.ToString()
                    ?? ReadScalarString(logEvent, "ExceptionText");
                if (string.IsNullOrWhiteSpace(exceptionText))
                    writer.WriteNull("Exception");
                else
                    writer.WriteString("Exception", exceptionText);

                if (TryReadScalarBool(logEvent, "IsDebug", out var isDebug))
                    writer.WriteBoolean("IsDebug", isDebug);

                writer.WriteEndObject();
            }

            output.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
        }

        private static string ResolveLevel(LogEvent logEvent)
        {
            var customLevel = ReadScalarString(logEvent, "AppLevel");
            if (!string.IsNullOrWhiteSpace(customLevel))
                return customLevel;

            return logEvent.Level switch
            {
                LogEventLevel.Verbose => "Trace",
                LogEventLevel.Debug => "Debug",
                LogEventLevel.Information => "Info",
                LogEventLevel.Warning => "Warning",
                LogEventLevel.Error => "Error",
                LogEventLevel.Fatal => "Fatal",
                _ => logEvent.Level.ToString(),
            };
        }

        private static string? ReadScalarString(LogEvent logEvent, string propertyName)
        {
            if (logEvent.Properties.TryGetValue(propertyName, out var value)
                && value is ScalarValue { Value: string text })
            {
                return text;
            }

            return null;
        }

        private static bool TryReadScalarBool(LogEvent logEvent, string propertyName, out bool result)
        {
            if (logEvent.Properties.TryGetValue(propertyName, out var value)
                && value is ScalarValue { Value: bool flag })
            {
                result = flag;
                return true;
            }

            result = false;
            return false;
        }
    }
}
