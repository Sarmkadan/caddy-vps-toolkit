#nullable enable

using System;
using CaddyVpsToolkit.Notifications;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Notifications
{
    /// <summary>
    /// Tests for DestinationValidator email, webhook URL, and phone number validation.
    /// </summary>
    [Trait("Category", "Unit")]
    public class DestinationValidatorTests
    {
        [Theory]
        [InlineData("https://hooks.example.com/services/abc")]
        [InlineData("http://example.com/notify")]
        [InlineData("https://example.com:8443/hook?token=1")]
        [InlineData("https://93.184.216.34/hook")]
        [InlineData("https://[2606:2800:220:1:248:1893:25c8:1946]/hook")]
        [InlineData("https://[::ffff:8.8.8.8]/hook")]
        [InlineData("https://11.0.0.1/hook")]
        [InlineData("https://172.32.0.1/hook")]
        [InlineData("https://100.128.0.1/hook")]
        [InlineData("https://localhost.example.com/hook")]
        public void ValidateWebhookUrl_WithPublicHttpOrHttps_ReturnsUrl(string url)
        {
            // Act
            var result = DestinationValidator.ValidateWebhookUrl(url);

            // Assert
            result.Should().Be(url);
        }

        [Fact]
        public void ValidateWebhookUrl_WithSurroundingWhitespace_ReturnsTrimmedUrl()
        {
            // Act
            var result = DestinationValidator.ValidateWebhookUrl("  https://example.com/hook  ");

            // Assert
            result.Should().Be("https://example.com/hook");
        }

        [Fact]
        public void ValidateWebhookUrl_WithNullOrEmptyAndAllowed_ReturnsInput()
        {
            // Act & Assert
            DestinationValidator.ValidateWebhookUrl(null!, allowNullOrEmpty: true).Should().BeNull();
            DestinationValidator.ValidateWebhookUrl(string.Empty, allowNullOrEmpty: true).Should().BeEmpty();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void ValidateWebhookUrl_WithNullOrEmptyAndNotAllowed_ThrowsArgumentException(string? url)
        {
            // Act
            Action act = () => DestinationValidator.ValidateWebhookUrl(url!);

            // Assert
            act.Should().Throw<ArgumentException>();
        }

        [Theory]
        [InlineData("not a url")]
        [InlineData("example.com/hook")]
        [InlineData("/relative/path")]
        public void ValidateWebhookUrl_WithInvalidFormat_ThrowsArgumentException(string url)
        {
            // Act
            Action act = () => DestinationValidator.ValidateWebhookUrl(url);

            // Assert
            act.Should().Throw<ArgumentException>();
        }

        [Theory]
        [InlineData("ftp://example.com/hook")]
        [InlineData("file:///etc/passwd")]
        [InlineData("gopher://example.com/")]
        [InlineData("ws://example.com/socket")]
        public void ValidateWebhookUrl_WithNonHttpScheme_ThrowsArgumentException(string url)
        {
            // Act
            Action act = () => DestinationValidator.ValidateWebhookUrl(url);

            // Assert
            act.Should().Throw<ArgumentException>().WithMessage("*http or https*");
        }

        [Theory]
        [InlineData("http://127.0.0.1:2019/config/")]
        [InlineData("http://127.1:2019/config/")]
        [InlineData("http://0x7f.0.0.1:2019/config/")]
        [InlineData("http://127.255.255.254/")]
        [InlineData("http://localhost:2019/config/")]
        [InlineData("http://LOCALHOST:2019/config/")]
        [InlineData("http://localhost./config/")]
        [InlineData("http://foo.localhost:2019/config/")]
        [InlineData("http://api.LOCALHOST./")]
        [InlineData("http://[::1]:2019/config/")]
        [InlineData("http://[0:0:0:0:0:0:0:1]:2019/config/")]
        [InlineData("http://[::ffff:127.0.0.1]:2019/config/")]
        [InlineData("http://[::ffff:7f00:1]:2019/config/")]
        [InlineData("http://[::ffff:10.0.0.1]/")]
        [InlineData("http://[::]:2019/config/")]
        [InlineData("http://0.0.0.0:2019/config/")]
        [InlineData("http://0/")]
        [InlineData("http://0.1.2.3/")]
        [InlineData("http://0.255.255.255/")]
        [InlineData("http://10.0.0.5/")]
        [InlineData("http://172.16.0.1/")]
        [InlineData("http://172.31.255.255/")]
        [InlineData("http://192.168.1.1/")]
        [InlineData("http://169.254.169.254/latest/meta-data/")]
        [InlineData("http://100.64.0.1/")]
        [InlineData("http://100.127.255.255/")]
        [InlineData("http://[fe80::1]/")]
        [InlineData("http://[fd00::1]/")]
        [InlineData("http://[fc00::1]/")]
        [InlineData("http://[fec0::1]/")]
        public void ValidateWebhookUrl_WithLocalOrPrivateAddress_ThrowsArgumentException(string url)
        {
            // Act
            Action act = () => DestinationValidator.ValidateWebhookUrl(url);

            // Assert
            act.Should().Throw<ArgumentException>().WithMessage("*localhost or private address*");
        }

        [Theory]
        [InlineData("https://[::ffff:8.8.8.8]/hook")]
        [InlineData("https://100.63.255.255/hook")]
        [InlineData("https://100.128.0.1/hook")]
        [InlineData("https://172.15.255.255/hook")]
        [InlineData("https://192.169.0.1/hook")]
        [InlineData("https://169.253.0.1/hook")]
        public void ValidateWebhookUrl_WithAddressJustOutsidePrivateRange_ReturnsUrl(string url)
        {
            // Act
            var result = DestinationValidator.ValidateWebhookUrl(url);

            // Assert
            result.Should().Be(url);
        }

        [Theory]
        [InlineData("a@b.co")]
        [InlineData("first.last+tag@sub.example.org")]
        public void ValidateEmail_WithValidAddress_ReturnsAddress(string email)
        {
            // Act
            var result = DestinationValidator.ValidateEmail(email);

            // Assert
            result.Should().Be(email);
        }

        [Fact]
        public void ValidateEmail_WithSurroundingWhitespace_ReturnsTrimmedAddress()
        {
            // Act
            var result = DestinationValidator.ValidateEmail(" a@b.co ");

            // Assert
            result.Should().Be("a@b.co");
        }

        [Theory]
        [InlineData("not-an-email")]
        [InlineData("a@")]
        [InlineData("@b.co")]
        [InlineData("a@b..co")]
        public void ValidateEmail_WithInvalidFormat_ThrowsArgumentException(string email)
        {
            // Act
            Action act = () => DestinationValidator.ValidateEmail(email);

            // Assert
            act.Should().Throw<ArgumentException>();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void ValidateEmail_WithNullOrEmptyAndNotAllowed_ThrowsArgumentException(string? email)
        {
            // Act
            Action act = () => DestinationValidator.ValidateEmail(email!);

            // Assert
            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void ValidateEmail_WithNullOrEmptyAndAllowed_ReturnsInput()
        {
            // Act & Assert
            DestinationValidator.ValidateEmail(null!, allowNullOrEmpty: true).Should().BeNull();
            DestinationValidator.ValidateEmail(string.Empty, allowNullOrEmpty: true).Should().BeEmpty();
        }

        [Theory]
        [InlineData("+1234567890")]
        [InlineData("123-456-7890")]
        [InlineData("+1 (555) 123-4567")]
        public void ValidatePhoneNumber_WithValidNumber_ReturnsNumber(string phone)
        {
            // Act
            var result = DestinationValidator.ValidatePhoneNumber(phone);

            // Assert
            result.Should().Be(phone);
        }

        [Fact]
        public void ValidatePhoneNumber_WithSurroundingWhitespace_ReturnsTrimmedNumber()
        {
            // Act
            var result = DestinationValidator.ValidatePhoneNumber("  +15551234567  ");

            // Assert
            result.Should().Be("+15551234567");
        }

        [Theory]
        [InlineData("12345")]
        [InlineData("phone-number")]
        [InlineData("+1-555-CALL-ME")]
        public void ValidatePhoneNumber_WithInvalidNumber_ThrowsArgumentException(string phone)
        {
            // Act
            Action act = () => DestinationValidator.ValidatePhoneNumber(phone);

            // Assert
            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void ValidatePhoneNumber_WithNullOrEmptyAndAllowed_ReturnsInput()
        {
            // Act & Assert
            DestinationValidator.ValidatePhoneNumber(null!, allowNullOrEmpty: true).Should().BeNull();
            DestinationValidator.ValidatePhoneNumber(string.Empty, allowNullOrEmpty: true).Should().BeEmpty();
        }

        [Fact]
        public void ValidateDestination_RoutesEachTypeToItsValidator()
        {
            // Act & Assert
            DestinationValidator.ValidateDestination(" a@b.co ", DestinationType.Email).Should().Be("a@b.co");
            DestinationValidator.ValidateDestination("https://example.com/hook", DestinationType.Webhook)
                .Should().Be("https://example.com/hook");
            DestinationValidator.ValidateDestination("+15551234567", DestinationType.Phone).Should().Be("+15551234567");
        }

        [Fact]
        public void ValidateDestination_WebhookToLocalhost_ThrowsArgumentException()
        {
            // Act
            Action act = () => DestinationValidator.ValidateDestination("http://localhost:2019/", DestinationType.Webhook);

            // Assert
            act.Should().Throw<ArgumentException>();
        }
    }
}
