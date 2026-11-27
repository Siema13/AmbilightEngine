using System;
using Vortice.DXGI;

namespace AmbilightEngine.Core.Capture
{
    /// <summary>
    /// Wykrywa przez DXGI (<see cref="IDXGIOutput6"/>), czy monitor ma aktywny tryb Windows HDR (ST.2084 / BT.2020).
    /// </summary>
    public static class HdrDisplayDetector
    {
        public static bool IsMonitorHdr(IntPtr hMonitor = default)
        {
            try
            {
                using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

                for (uint adapterIndex = 0; factory.EnumAdapters1(adapterIndex, out IDXGIAdapter1 adapter).Success; adapterIndex++)
                {
                    using (adapter)
                    {
                        for (uint outputIndex = 0; adapter.EnumOutputs(outputIndex, out IDXGIOutput output).Success; outputIndex++)
                        {
                            using (output)
                            {
                                using IDXGIOutput6? output6 = output.QueryInterfaceOrNull<IDXGIOutput6>();
                                if (output6 is null)
                                {
                                    continue;
                                }

                                OutputDescription1 desc = output6.Description1;
                                if (hMonitor != IntPtr.Zero && desc.Monitor != hMonitor)
                                {
                                    continue;
                                }

                                if (desc.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020)
                                {
                                    return true;
                                }

                                if (hMonitor != IntPtr.Zero)
                                {
                                    return false;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DIAG] HdrDisplayDetector: nie udało się sprawdzić trybu HDR ({ex.Message})");
            }

            return false;
        }
    }
}
