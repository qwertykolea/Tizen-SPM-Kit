using System;
using System.IO;
using decrypt_spm.Core.Services;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class AutostartServiceTests
    {
        [Fact]
        public void SetEnabled_PersistsAcrossInstancesWithoutBom()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_autostart_" + Guid.NewGuid().ToString("N"));
            try
            {
                var svc1 = new AutostartService(tempRoot);
                Assert.True(svc1.IsEnabled);

                svc1.SetEnabled(false);
                Assert.False(svc1.IsEnabled);

                byte[] raw = File.ReadAllBytes(Path.Combine(tempRoot, "autostart.json"));
                Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);

                var svc2 = new AutostartService(tempRoot);
                Assert.False(svc2.IsEnabled);

                svc2.SetEnabled(true);
                var svc3 = new AutostartService(tempRoot);
                Assert.True(svc3.IsEnabled);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        [Theory]
        [InlineData(true, false, "http://tizen.org/appcontrol/operation/default", null, null, null, true)]
        [InlineData(true, false, "http://tizen.org/appcontrol/operation/launch_on_event", "file:///tmp/firstscreen_done", null, null, true)]
        [InlineData(false, false, null, null, null, null, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/default", null, null, null, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/default", null, "org.tizen.app-launcher", null, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/launch_on_event", "file:///tmp/firstscreen_done", null, null, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/launch_on_event", null, AutostartService.UiApplicationId, AutostartService.UiLaunchSourceValue, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/default", "file:///tmp/firstscreen_done", AutostartService.UiApplicationId, AutostartService.UiLaunchSourceValue, false)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/default", null, AutostartService.UiApplicationId, null, true)]
        [InlineData(false, false, "http://tizen.org/appcontrol/operation/default", null, null, AutostartService.UiLaunchSourceValue, true)]
        [InlineData(false, true, "http://tizen.org/appcontrol/operation/default", null, null, null, true)]
        public void ShouldAllowLaunch_EnforcesStrictColdBootPolicy(
            bool autostartEnabled,
            bool runtimeAlreadyStarted,
            string? operation,
            string? uri,
            string? callerAppId,
            string? launchSource,
            bool expected)
        {
            bool actual = AutostartService.ShouldAllowLaunch(
                autostartEnabled,
                runtimeAlreadyStarted,
                operation,
                uri,
                callerAppId,
                launchSource);

            Assert.Equal(expected, actual);
        }
    }
}
