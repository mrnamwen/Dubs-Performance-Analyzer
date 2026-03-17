using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using Verse;

namespace Analyzer.Profiling
{
    /// <summary>
    /// Lightweight HTTP server that serves DPA profiling data as JSON.
    /// Designed to be polled by Claude Code or other local tools.
    /// Listens on localhost only — no external network exposure.
    /// </summary>
    public static class ProfileHttpServer
    {
        private static HttpListener listener;
        private static Thread listenerThread;
        private static volatile bool running;

        public static bool IsRunning => running;
        public static int Port => Settings.httpServerPort;

        public static void Start()
        {
            if (running) return;

            try
            {
                listener = new HttpListener();
                listener.Prefixes.Add($"http://localhost:{Settings.httpServerPort}/");
                listener.Start();
                running = true;

                listenerThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "DPA-HttpServer"
                };
                listenerThread.Start();

                ThreadSafeLogger.Message($"[Analyzer] HTTP server started on http://localhost:{Settings.httpServerPort}/");
            }
            catch (Exception e)
            {
                ThreadSafeLogger.ReportException(e, "[Analyzer] Failed to start HTTP server");
                running = false;
            }
        }

        public static void Stop()
        {
            if (!running) return;

            running = false;
            try
            {
                listener?.Stop();
                listener?.Close();
                listenerThread?.Join(2000);
            }
            catch (Exception e)
            {
                ThreadSafeLogger.ReportException(e, "[Analyzer] Error stopping HTTP server");
            }
            finally
            {
                listener = null;
                listenerThread = null;
            }

            ThreadSafeLogger.Message("[Analyzer] HTTP server stopped");
        }

        private static void ListenLoop()
        {
            while (running)
            {
                try
                {
                    var context = listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => HandleRequest(context));
                }
                catch (HttpListenerException)
                {
                    // Expected when listener is stopped
                    if (!running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    if (running)
                        ThreadSafeLogger.ReportException(e, "[Analyzer] HTTP listener error");
                }
            }
        }

        private static void HandleRequest(HttpListenerContext context)
        {
            try
            {
                var request = context.Request;
                var response = context.Response;

                // CORS headers for local dev tools
                response.Headers.Add("Access-Control-Allow-Origin", "*");
                response.Headers.Add("Access-Control-Allow-Methods", "GET, OPTIONS");
                response.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

                if (request.HttpMethod == "OPTIONS")
                {
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }

                if (request.HttpMethod != "GET")
                {
                    SendJson(response, 405, "{\"error\": \"Method not allowed\"}");
                    return;
                }

                var path = request.Url.AbsolutePath.TrimEnd('/');
                string json;

                switch (path)
                {
                    case "":
                    case "/":
                        json = BuildHelpJson();
                        break;

                    case "/api/status":
                        json = BuildStatusJson();
                        break;

                    case "/api/summary":
                        json = ProfileExporter.BuildSummaryJson();
                        break;

                    case "/api/profiles":
                        json = ProfileExporter.BuildSummaryJson();
                        break;

                    case "/api/snapshot":
                        json = ProfileExporter.BuildFullSnapshotJson();
                        break;

                    case "/api/export":
                        var filePath = ProfileExporter.ExportFullSnapshot();
                        json = "{\"status\": \"exported\", \"path\": " + JsonEscape(filePath) + "}";
                        break;

                    default:
                        if (path.StartsWith("/api/profiler/"))
                        {
                            var key = Uri.UnescapeDataString(path.Substring("/api/profiler/".Length));
                            json = ProfileExporter.BuildProfilerDetailJson(key);
                        }
                        else
                        {
                            json = "{\"error\": \"Not found\", \"path\": " + JsonEscape(path) + "}";
                            SendJson(response, 404, json);
                            return;
                        }
                        break;
                }

                SendJson(response, 200, json);
            }
            catch (Exception e)
            {
                try
                {
                    var errorJson = "{\"error\": " + JsonEscape(e.Message) + "}";
                    SendJson(context.Response, 500, errorJson);
                }
                catch { /* Best effort */ }
            }
        }

        private static void SendJson(HttpListenerResponse response, int statusCode, string json)
        {
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            var buffer = Encoding.UTF8.GetBytes(json);
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.Close();
        }

        private static string BuildStatusJson()
        {
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"server\": \"Dubs Performance Analyzer\",\n");
            sb.Append("  \"version\": \"1.6.0.1\",\n");
            sb.Append("  \"timestamp\": \"").Append(DateTime.Now.ToString("o")).Append("\",\n");
            sb.Append("  \"isProfiling\": ").Append(Analyzer.CurrentlyProfiling ? "true" : "false").Append(",\n");
            sb.Append("  \"isPaused\": ").Append(Analyzer.CurrentlyPaused ? "true" : "false").Append(",\n");
            sb.Append("  \"category\": \"").Append(GUIController.CurrentCategory.ToString()).Append("\",\n");
            sb.Append("  \"logCount\": ").Append(Analyzer.GetCurrentLogCount).Append(",\n");
            sb.Append("  \"profilerCount\": ").Append(ProfileController.Profiles.Count).Append(",\n");
            sb.Append("  \"updateAverageMs\": ").Append(ProfileController.updateAverage.ToString("F4")).Append("\n");
            sb.Append("}");
            return sb.ToString();
        }

        private static string BuildHelpJson()
        {
            return @"{
  ""server"": ""Dubs Performance Analyzer - HTTP API"",
  ""endpoints"": {
    ""GET /"": ""This help message"",
    ""GET /api/status"": ""Server status and profiling state"",
    ""GET /api/summary"": ""Current profile logs with mod attribution (compact, no time-series)"",
    ""GET /api/profiles"": ""Alias for /api/summary"",
    ""GET /api/snapshot"": ""Full snapshot including time-series ring buffers for all profilers"",
    ""GET /api/profiler/{key}"": ""Detailed time-series data for a single profiler by key"",
    ""GET /api/export"": ""Export full snapshot to JSON file on disk, returns file path""
  },
  ""usage"": ""Open the DPA window in-game, select a Tick/Update/GUI category, then poll these endpoints to retrieve live profiling data."",
  ""note"": ""Profiling data is only available when the analyzer window is open and actively profiling a category.""
}";
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
        }
    }
}
