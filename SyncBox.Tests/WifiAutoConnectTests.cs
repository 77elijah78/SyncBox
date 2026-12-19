using System;
using System.IO;
using System.Linq;
using System.Reflection;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class WifiAutoConnectTests
    {
        [Fact]
        public void TheWifiTransportNeverTakesABaudRate()
        {
            ConstructorInfo constructor = Assert.Single(typeof(TcpTransport).GetConstructors());

            Assert.Equal(
                new[] { typeof(string), typeof(int) },
                constructor.GetParameters().Select(parameter => parameter.ParameterType));

            Assert.DoesNotContain(
                constructor.GetParameters(),
                parameter => parameter.Name!.Contains("baud", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void OnlyTheSerialTransportCarriesTheFixedBaudRate()
        {
            ConstructorInfo serial = Assert.Single(typeof(SerialTransport).GetConstructors());

            Assert.Equal(
                new[] { typeof(string), typeof(int) },
                serial.GetParameters().Select(parameter => parameter.ParameterType));
            Assert.Contains(
                serial.GetParameters(),
                parameter => parameter.Name!.Contains("baud", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void AutoConnectIsOnByDefaultForANewSettingsFile()
        {
            string path = Path.Combine(
                Path.GetTempPath(),
                "syncbox-wifi-" + Guid.NewGuid().ToString("N") + ".json");

            try
            {
                var service = new SettingsService(path);

                Assert.True(service.Load().AutoConnectController);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void AutoConnectChoiceIsSavedAndReloaded()
        {
            string path = Path.Combine(
                Path.GetTempPath(),
                "syncbox-wifi-" + Guid.NewGuid().ToString("N") + ".json");

            try
            {
                var service = new SettingsService(path);

                Assert.True(service.TrySave(new AppSettings { AutoConnectController = false }));
                Assert.False(service.Load().AutoConnectController);

                Assert.True(service.TrySave(new AppSettings { AutoConnectController = true }));
                Assert.True(service.Load().AutoConnectController);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void TheWifiPortDefaultsToTelnet()
        {
            Assert.Equal(23, new AppSettings().Port);
            Assert.Equal(TcpDiscovery.DefaultPort, new AppSettings().Sanitized().Port);
        }

        [Fact]
        public void AnOldUdpSettingsFileMovesToTheTelnetPort()
        {
            var settings = new AppSettings { Port = 1234 }.Sanitized();

            Assert.Equal(TcpDiscovery.DefaultPort, settings.Port);
        }

        [Fact]
        public void SavingSettingsInWifiModeStillPinsTheSerialBaudRate()
        {
            var settings = new AppSettings { UseWifi = true, BaudRate = 115200 }.Sanitized();

            Assert.True(settings.UseWifi);
            Assert.Equal(LedLimits.FixedBaudRate, settings.BaudRate);
        }
    }
}
