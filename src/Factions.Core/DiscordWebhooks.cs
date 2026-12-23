using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>The two Discord webhooks a server posts to.</summary>
    public enum DiscordChannel { Admin, Public }

    /// <summary>
    /// <c>discord_webhooks.json</c> in the data directory: one file for every shard of a cluster. An
    /// empty URL turns that channel off. The file holds secrets (a webhook URL is its own credential),
    /// so nothing prints a URL back, and it is never part of a deploy.
    /// </summary>
    public sealed class DiscordWebhookConfig
    {
        public const string FileName = "discord_webhooks.json";

        public string AdminWebhookUrl { get; set; }
        public string PublicWebhookUrl { get; set; }

        /// <summary>Nexus server id (as a string; "0" for a standalone server) to the name a message
        /// is prefixed with. An id not listed is shown as <c>server &lt;id&gt;</c>.</summary>
        public Dictionary<string, string> ServerLabels { get; set; }

        /// <summary>The file written when none exists: both channels off, no labels.</summary>
        public static string PlaceholderJson()
        {
            var c = new DiscordWebhookConfig
            {
                AdminWebhookUrl = "", PublicWebhookUrl = "", ServerLabels = new Dictionary<string, string>(),
            };
            return JsonConvert.SerializeObject(c, Formatting.Indented);
        }

        /// <summary>Throws on malformed JSON; absent keys read as unset.</summary>
        public static DiscordWebhookConfig Parse(string json)
        {
            var c = JsonConvert.DeserializeObject<DiscordWebhookConfig>(json ?? "") ?? new DiscordWebhookConfig();
            if (c.ServerLabels == null) c.ServerLabels = new Dictionary<string, string>();
            return c;
        }

        public string UrlFor(DiscordChannel channel)
        {
            string url = channel == DiscordChannel.Admin ? AdminWebhookUrl : PublicWebhookUrl;
            return string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        }

        public string LabelFor(int serverId)
        {
            string key = serverId.ToString(CultureInfo.InvariantCulture);
            string label;
            if (ServerLabels != null && ServerLabels.TryGetValue(key, out label) && !string.IsNullOrWhiteSpace(label))
                return label.Trim();
            return serverId == 0 ? "standalone" : "server " + key;
        }

        private static readonly string[] Hosts = { "discord.com", "discordapp.com", "ptb.discord.com", "canary.discord.com" };

        /// <summary>An https URL on Discord's own host under <c>/api/webhooks/</c>. Anything else is
        /// refused, so a typo cannot send admin traffic to another host.</summary>
        public static bool IsWebhookUrl(string url)
        {
            Uri u;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out u)) return false;
            if (!string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            bool host = false;
            for (int i = 0; i < Hosts.Length; i++)
                if (string.Equals(u.Host, Hosts[i], StringComparison.OrdinalIgnoreCase)) host = true;
            return host && u.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase)
                   && u.AbsolutePath.Length > "/api/webhooks/".Length;
        }

        /// <summary>The webhook id's last four digits: enough to tell two hooks apart, never the token.</summary>
        public static string Fingerprint(string url)
        {
            Uri u;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out u)) return "?";
            string[] parts = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            // api / webhooks / <id> / <token>
            string id = parts.Length >= 3 ? parts[2] : "";
            return id.Length > 4 ? "..." + id.Substring(id.Length - 4) : (id.Length > 0 ? id : "?");
        }
    }

    /// <summary>Discord webhook message bodies.</summary>
    public static class DiscordMessage
    {
        /// <summary>Discord's limit on <c>content</c>.</summary>
        public const int MaxContent = 2000;

        /// <summary>Backslash-escapes Discord markdown in a value a player chose, such as a name.</summary>
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if (c == '\\' || c == '*' || c == '_' || c == '~' || c == '`' || c == '|' || c == '>' || c == '#')
                    sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>A major broadcast, posted at once: <c>Special news bulletin</c>, the outlet when a
        /// faction speaks, then the headline. Null when there is no headline.</summary>
        public static string Bulletin(NewsItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Headline)) return null;
            string outlet = string.IsNullOrEmpty(item.SourceName) ? "" : ", " + Escape(item.SourceName);
            return "**Special news bulletin" + outlet + ":** " + Escape(item.Headline);
        }

        /// <summary>A digest as one message, one bullet a line. Lines past Discord's limit are left out
        /// whole; they come last, so they are the least important. Null when the digest has no line.</summary>
        public static string Digest(NewsDigest digest)
        {
            if (digest == null || digest.Lines.Count == 0) return null;
            var sb = new StringBuilder("**System news**");
            foreach (NewsDigestLine line in digest.Lines)
            {
                string text = "\n- " + (string.IsNullOrEmpty(line.Outlet) ? "" : "**" + Escape(line.Outlet) + ":** ") + Escape(line.Text);
                if (sb.Length + text.Length > MaxContent) break;
                sb.Append(text);
            }
            return sb.ToString();
        }

        /// <summary>The POST body: content cut to <see cref="MaxContent"/>, and no mentions parsed,
        /// so a name like <c>@everyone</c> pings nobody.</summary>
        public static string Payload(string content, string username)
        {
            string text = content ?? "";
            if (text.Length > MaxContent) text = text.Substring(0, MaxContent - 3) + "...";
            var body = new Dictionary<string, object>
            {
                { "content", text },
                { "allowed_mentions", new Dictionary<string, object> { { "parse", new string[0] } } },
            };
            if (!string.IsNullOrEmpty(username)) body["username"] = username;
            return JsonConvert.SerializeObject(body);
        }

        /// <summary>The wait Discord asks for in a 429 body (<c>retry_after</c>, seconds), or null.</summary>
        public static double? RetryAfterSeconds(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            try
            {
                var o = Newtonsoft.Json.Linq.JObject.Parse(body);
                var v = o["retry_after"];
                if (v == null) return null;
                double s = (double)v;
                return s >= 0 ? s : (double?)null;
            }
            catch { return null; }
        }
    }
}
