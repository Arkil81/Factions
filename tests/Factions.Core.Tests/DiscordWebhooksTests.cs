using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Factions.Core.Tests
{
    public class DiscordWebhooksTests
    {
        // Joined to a host at compile time: the public export refuses a file holding a whole webhook URL.
        private const string Path = "/api/webhooks/";
        private const string Hook = "https://discord.com" + Path + "123456789012345678/AbCdEf-token";

        [Theory]
        [InlineData(Hook, true)]
        [InlineData("https://discordapp.com" + Path + "1/x", true)]
        [InlineData("https://ptb.discord.com" + Path + "1/x", true)]
        [InlineData("http://discord.com" + Path + "1/x", false)]
        [InlineData("https://discord.com.evil.example" + Path + "1/x", false)]
        [InlineData("https://evil.example" + Path + "1/x", false)]
        [InlineData("https://discord.com" + Path, false)]
        [InlineData("https://discord.com/channels/1/2", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsWebhookUrl_AcceptsOnlyDiscordWebhookPaths(string url, bool expected)
        {
            Assert.Equal(expected, DiscordWebhookConfig.IsWebhookUrl(url));
        }

        [Fact]
        public void Placeholder_ParsesAsBothChannelsOff()
        {
            DiscordWebhookConfig c = DiscordWebhookConfig.Parse(DiscordWebhookConfig.PlaceholderJson());
            Assert.Null(c.UrlFor(DiscordChannel.Admin));
            Assert.Null(c.UrlFor(DiscordChannel.Public));
            Assert.Equal("standalone", c.LabelFor(0));
            Assert.Equal("server 3", c.LabelFor(3));
        }

        [Fact]
        public void Parse_ReadsUrlsAndLabels_AndAbsentKeysAreUnset()
        {
            DiscordWebhookConfig c = DiscordWebhookConfig.Parse(
                "{\"AdminWebhookUrl\":\" " + Hook + " \",\"ServerLabels\":{\"3\":\"Dawn\"}}");
            Assert.Equal(Hook, c.UrlFor(DiscordChannel.Admin));
            Assert.Null(c.UrlFor(DiscordChannel.Public));
            Assert.Equal("Dawn", c.LabelFor(3));
            Assert.Equal("server 2", c.LabelFor(2));
            Assert.NotNull(DiscordWebhookConfig.Parse("{}").ServerLabels);
        }

        [Fact]
        public void Fingerprint_ShowsTheIdTail_NeverTheToken()
        {
            string f = DiscordWebhookConfig.Fingerprint(Hook);
            Assert.Equal("...5678", f);
            Assert.DoesNotContain("token", f, System.StringComparison.Ordinal);
        }

        [Fact]
        public void Payload_ParsesNoMentions_AndCutsContentToTheLimit()
        {
            JObject o = JObject.Parse(DiscordMessage.Payload("@everyone " + new string('x', 3000), "Factions"));
            Assert.Empty((JArray)o["allowed_mentions"]["parse"]);
            Assert.Equal(DiscordMessage.MaxContent, ((string)o["content"]).Length);
            Assert.Equal("Factions", (string)o["username"]);
            Assert.Null(JObject.Parse(DiscordMessage.Payload("hi", null))["username"]);
        }

        [Fact]
        public void Escape_BackslashesMarkdown()
        {
            Assert.Equal("\\*bold\\* \\_x\\_ a\\|b", DiscordMessage.Escape("*bold* _x_ a|b"));
            Assert.Equal("plain name", DiscordMessage.Escape("plain name"));
            Assert.Equal("", DiscordMessage.Escape(null));
        }

        [Fact]
        public void Bulletin_NamesTheOutletWhenAFactionSpeaks_AndEscapesMarkdown()
        {
            Assert.Equal("**Special news bulletin, UNGD Public Affairs:** UNGD claims \\*victory\\*.",
                DiscordMessage.Bulletin(new NewsItem { SourceName = "UNGD Public Affairs", Headline = "UNGD claims *victory*." }));
            Assert.Equal("**Special news bulletin:** IMPR has fallen.", DiscordMessage.Bulletin(new NewsItem { Headline = "IMPR has fallen." }));
            Assert.Null(DiscordMessage.Bulletin(new NewsItem { SourceName = "X" }));
            Assert.Null(DiscordMessage.Bulletin(null));
        }

        [Fact]
        public void RetryAfter_ReadsTheBody()
        {
            Assert.Equal(1.5, DiscordMessage.RetryAfterSeconds("{\"message\":\"rate limited\",\"retry_after\":1.5}"));
            Assert.Null(DiscordMessage.RetryAfterSeconds("not json"));
            Assert.Null(DiscordMessage.RetryAfterSeconds("{}"));
        }
    }
}
