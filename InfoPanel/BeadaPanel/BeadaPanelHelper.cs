using AsyncKeyedLock;
using InfoPanel.BeadaPanel.StatusLink;
using InfoPanel.Utils;
using LibUsbDotNet;
using LibUsbDotNet.Main;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace InfoPanel.BeadaPanel
{
    internal static class BeadaPanelHelper
    {
        private static readonly ILogger Logger = Log.ForContext(typeof(BeadaPanelHelper));
        private static readonly TypedMemoryCache<BeadaPanelInfo> _panelInfoCache = new();
        private static readonly AsyncNonKeyedLocker _lock = new(1);

        public static async Task<BeadaPanelInfo?> GetPanelInfoAsync(UsbRegistry usbRegistry)
        {
            using (await _lock.LockAsync())
            {
                try
                {
                    return await Task.Run(() =>
                    {
                        return GetPanelInfo(usbRegistry);
                    });
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "BeadaPanelHelper: Error claiming USB interface");
                }
            }
            return null;
        }

        private static BeadaPanelInfo? GetPanelInfo(UsbRegistry usbRegistry)
        {
            if (_panelInfoCache.TryGetValue(usbRegistry.DevicePath, out var result))
            {
                return result;
            }

            // Try to open the specific device
            using var usbDevice = usbRegistry.Device;

            if (usbDevice == null)
            {
                Logger.Warning("StatusLink Query: Could not open USB device {DevicePath}", usbRegistry.DevicePath);
                return null;
            }

            if (usbDevice is IUsbDevice wholeUsbDevice)
            {
                wholeUsbDevice.SetConfiguration(1);
                wholeUsbDevice.ClaimInterface(0);
            }

            var infoMessage = new StatusLinkMessage
            {
                Type = StatusLinkMessageType.GetPanelInfo
            };

            using var writer = usbDevice.OpenEndpointWriter(WriteEndpointID.Ep02);
            var writeResult = writer.Write(infoMessage.ToBuffer(), 1000, out int _);

            if (writeResult != ErrorCode.None)
            {
                Logger.Error("StatusLink Query: Write failed with error {ErrorCode}", writeResult);
                _panelInfoCache.Remove(usbRegistry.DevicePath);
                ResetUsbDevice(usbRegistry, usbDevice);
                return null;
            }

            // Read response
            byte[] responseBuffer = new byte[100];
            using var reader = usbDevice.OpenEndpointReader(ReadEndpointID.Ep02);
            var readResult = reader.Read(responseBuffer, 1000, out int bytesRead);

            if (readResult != ErrorCode.None || bytesRead == 0)
            {
                Log.Error("StatusLink Query: Read failed with error {ErrorCode}, bytes read: {BytesRead}", readResult, bytesRead);
                _panelInfoCache.Remove(usbRegistry.DevicePath);
                ResetUsbDevice(usbRegistry, usbDevice);
                return null;
            }

            // Parse panel info
            var panelInfo = BeadaPanelParser.ParsePanelInfoResponse(responseBuffer);
            if (panelInfo != null)
            {

                _panelInfoCache.Set(usbRegistry.DevicePath, panelInfo, new MemoryCacheEntryOptions()
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(2)
                });

                Log.Information("StatusLink Query: Successfully parsed panel info for serial {SerialNumber}", panelInfo.SerialNumber);
            }

            return panelInfo;
        }

        internal static void ResetUsbDevice(
            UsbRegistry? usbRegistry = null,
            UsbDevice? usbDevice = null)
        {
            try
            {
                try
                {
                    usbDevice?.Close();
                }
                catch (Exception ex)
                {
                    Logger.Warning(ex, "BeadaPanel: Could not close USB device handle");
                }

                PowerCycleUsbDevice(usbRegistry);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "BeadaPanel: Could not reset USB device");
            }
        }

        private static void ReenumerateUsbDevice(UsbRegistry? usbRegistry)
        {
            if (usbRegistry?.DeviceProperties["DeviceID"] is not string deviceId ||
                string.IsNullOrWhiteSpace(deviceId))
            {
                Logger.Warning("BeadaPanel: Cannot re-enumerate USB device because DeviceID is unavailable");
                return;
            }

            try
            {
                uint devInst;
                const uint cmLocateFlagsNormal = 0;
                var locateResult = CM_Locate_DevNode(out devInst, deviceId, cmLocateFlagsNormal);
                if (locateResult != 0)
                {
                    Logger.Warning("BeadaPanel: CM_Locate_DevNode failed for {DeviceId} with code {Code}",
                        deviceId, locateResult);
                    return;
                }

                const uint cmReenumerateNormal = 0;
                var reenumerateResult = CM_Reenumerate_DevNode(devInst, cmReenumerateNormal);
                if (reenumerateResult == 0)
                {
                    Logger.Warning("BeadaPanel: Requested Windows USB re-enumeration for {DeviceId}", deviceId);
                }
                else
                {
                    Logger.Warning("BeadaPanel: CM_Reenumerate_DevNode failed for {DeviceId} with code {Code}",
                        deviceId, reenumerateResult);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "BeadaPanel: Windows USB re-enumeration failed");
            }
        }

        private static void PowerCycleUsbDevice(UsbRegistry? usbRegistry)
        {
            if (usbRegistry?.DeviceProperties["DeviceID"] is not string deviceId ||
                string.IsNullOrWhiteSpace(deviceId))
            {
                return;
            }

            try
            {
                uint devInst;
                const uint cmLocateFlagsNormal = 0;
                var locateResult = CM_Locate_DevNode(out devInst, deviceId, cmLocateFlagsNormal);
                if (locateResult != 0)
                {
                    return;
                }

                const uint cmDisableAbsolute = 1;
                const uint cmDisableUiNotOk = 4;
                var disableResult = CM_Disable_DevNode(devInst, cmDisableAbsolute | cmDisableUiNotOk);
                if (disableResult != 0)
                {
                    var resultName = disableResult == 23 ? "CR_REMOVE_VETOED" : $"CR_{disableResult}";
                    Logger.Warning("BeadaPanel: Absolute devnode disable failed for {DeviceId}: {ResultName} ({Code})",
                        deviceId, resultName, disableResult);
                    return;
                }

                Logger.Warning("BeadaPanel: Disabled USB devnode for recovery: {DeviceId}", deviceId);
                Thread.Sleep(1500);

                var enableResult = CM_Enable_DevNode(devInst, 0);
                if (enableResult == 0)
                {
                    Logger.Warning("BeadaPanel: Re-enabled USB devnode: {DeviceId}", deviceId);
                    Thread.Sleep(1500);
                    ReenumerateUsbDevice(usbRegistry);
                }
                else
                {
                    Logger.Warning("BeadaPanel: Devnode enable failed for {DeviceId} with code {Code}",
                        deviceId, enableResult);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "BeadaPanel: Windows USB devnode power cycle failed");
            }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint CM_Locate_DevNode(
            out uint pdnDevInst,
            string pDeviceID,
            uint ulFlags);

        [DllImport("cfgmgr32.dll", SetLastError = true)]
        private static extern uint CM_Reenumerate_DevNode(
            uint dnDevInst,
            uint ulFlags);

        [DllImport("cfgmgr32.dll", SetLastError = true)]
        private static extern uint CM_Disable_DevNode(
            uint dnDevInst,
            uint ulFlags);

        [DllImport("cfgmgr32.dll", SetLastError = true)]
        private static extern uint CM_Enable_DevNode(
            uint dnDevInst,
            uint ulFlags);
    }
}
