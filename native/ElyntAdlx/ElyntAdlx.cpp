// A thin, flat C bridge from the service to AMD ADLX: GPU tuning, the PC checks' reads, and the 3D graphics settings
// AMD Software sets for every game. The service P/Invokes these functions (src/Elynt.Windows/AdlxGpuTuning.cs and its
// partial files); the ABI is ours, so a wrong ADLX vtable can never be called from C#.
//
// Build (x64 Native Tools prompt, with https://github.com/GPUOpen-LibrariesAndSDKs/ADLX checked out at %ADLX%):
//   cl /nologo /O2 /EHsc /LD /std:c++17 /I"%ADLX%" ElyntAdlx.cpp "%ADLX%\SDK\ADLXHelper\Windows\Cpp\ADLXHelper.cpp" ^
//      "%ADLX%\SDK\Platform\Windows\WinAPIs.cpp" /Fe:elynt_adlx.dll
// and put elynt_adlx.dll next to Elynt.Service.exe. ADLX itself (amdadlx64.dll) ships with the AMD driver.
// AMD's ADLX SDK licence allows shipping this only in object-code form, inside this app.
//
// Every function returns 0 on success, -1 when not supported, or another ADLX_RESULT error code. Nothing here is verified on real hardware yet.

#include "SDK/ADLXHelper/Windows/Cpp/ADLXHelper.h"
#include "SDK/Include/I3DSettings.h"
#include "SDK/Include/IGPUAutoTuning.h"
#include "SDK/Include/IGPUManualFanTuning.h"
#include "SDK/Include/IGPUManualGFXTuning.h"
#include "SDK/Include/IGPUManualPowerTuning.h"
#include "SDK/Include/IGPUManualVRAMTuning.h"
#include "SDK/Include/IGPUTuning.h"
#include "SDK/Include/IGPUTuning1.h"
#include "SDK/Include/ISmartAccessMemory.h"
#include "SDK/Include/IPerformanceMonitoring.h"

#include <windows.h>
#include <atomic>
#include <cstring>

using namespace adlx;

namespace
{
    ADLXHelper g_adlx;
    IADLXGPUTuningServicesPtr g_tuning;
    IADLXGPUListPtr g_gpus;
    IADLX3DSettingsServicesPtr g_3d;
    IADLX3DSettingsChangedHandlingPtr g_3dChanges;
    std::atomic<long long> g_3dChangeCount{0};

    enum Control { MinClock = 0, MaxClock = 1, Voltage = 2, VramMaxClock = 3, PowerLimit = 4, FanSpeed = 5 };
    enum AutoKind { OverclockGpu = 0, UndervoltGpu = 1, OverclockVram = 2 };

    struct Range { int min; int max; int step; int current; };

    // For the PC checks: whether the GPU is a graphics card, and its Smart Access Memory (AMD's Resizable BAR).
    // sam: 0 unknown (this driver's ADLX has no Smart Access Memory interface), 1 on, 2 off, 3 not supported.
    struct Links { int discrete; int sam; };

    // For the checks during a game: the GPU's edge and hotspot temperatures in degrees C, the top of the range ADLX
    // reports for each, its graphics clock in MHz and its usage in percent. Each is -1 when the driver doesn't report it.
    struct Speed { double temperature; double hotspot; double temperatureMax; double hotspotMax; int clockMhz; double usage; };

    // The 3D graphics settings, numbered as the managed side numbers them (src/Elynt.Core/Drivers/AmdAdlxSettings.cs).
    enum Setting3dKind { AntiLag = 0, Chill = 1, Boost = 2, EnhancedSync = 3, WaitForVerticalRefresh = 4, FrameRateTargetControl = 5 };

    // One 3D setting: whether the GPU supports it, its switch (IsEnabled), and its own value: Anti-Lag's level
    // (ADLX_ANTILAG_STATE), Wait for Vertical Refresh's mode (ADLX_WAIT_FOR_VERTICAL_REFRESH_MODE) or Frame Rate Target
    // Control's frame rate; 0 for Chill, Boost and Enhanced Sync, whose own values the app leaves alone.
    struct Setting3d { int supported; int enabled; int value; };

    // Counts ADLX's 3D settings-changed events, a change by anyone; the service reads the count. It returns at once,
    // as ADLX asks of a listener.
    class SettingsChanged : public IADLX3DSettingsChangedListener
    {
    public:
        adlx_bool ADLX_STD_CALL On3DSettingsChanged(IADLX3DSettingsChangedEvent*) override
        {
            ++g_3dChangeCount;
            return true;
        }
    };
    SettingsChanged g_3dListener;

    // The 3D settings services, fetched on first use; ADLX's settings-changed event is listened to from then on.
    ADLX_RESULT Services3d()
    {
        if (g_3d) return ADLX_OK;
        if (!g_gpus) return ADLX_NOT_SUPPORTED; // elynt_adlx_init didn't succeed
        IADLXSystem* system = g_adlx.GetSystemServices();
        if (!system) return ADLX_FAIL;
        ADLX_RESULT res = system->Get3DSettingsServices(&g_3d);
        if (ADLX_FAILED(res)) return res;
        if (ADLX_SUCCEEDED(g_3d->Get3DSettingsChangedHandling(&g_3dChanges)) && g_3dChanges)
            g_3dChanges->Add3DSettingsEventListener(&g_3dListener);
        return ADLX_OK;
    }

    // The GPU whose 3D settings the app reads and sets: the first AMD graphics card, else the first AMD GPU (the
    // processor's own Radeon graphics).
    ADLX_RESULT Gpu3d(IADLXGPUPtr& gpu)
    {
        if (!g_gpus || g_gpus->Size() == 0) return ADLX_NOT_SUPPORTED;
        for (adlx_uint i = 0; i < g_gpus->Size(); ++i)
        {
            IADLXGPUPtr candidate;
            ADLX_GPU_TYPE type = GPUTYPE_UNDEFINED;
            if (ADLX_SUCCEEDED(g_gpus->At(i, &candidate)) && ADLX_SUCCEEDED(candidate->Type(&type)) && type == GPUTYPE_DISCRETE)
            {
                gpu = candidate;
                return ADLX_OK;
            }
        }
        return g_gpus->At(0, &gpu);
    }

    // Reads a switched feature: whether it's supported and on. Leaves out->supported 0 when the GPU lacks it.
    template <typename Feature>
    ADLX_RESULT ReadSwitch(const Feature& feature, Setting3d* out)
    {
        adlx_bool supported = false;
        if (ADLX_FAILED(feature->IsSupported(&supported)) || !supported) return ADLX_OK;
        adlx_bool enabled = false;
        ADLX_RESULT res = feature->IsEnabled(&enabled);
        if (ADLX_FAILED(res)) return res;
        out->supported = 1;
        out->enabled = enabled ? 1 : 0;
        return ADLX_OK;
    }

    // Sets a switched feature's own value and its switch, writing only what changes. The value goes in while the
    // feature is on where it can: the switch goes on first when the feature is being turned on, and off last.
    template <typename Feature, typename SetValue>
    ADLX_RESULT SetSwitch(const Feature& feature, int enabled, SetValue setValue)
    {
        adlx_bool now = false;
        ADLX_RESULT res = feature->IsEnabled(&now);
        if (ADLX_FAILED(res)) return res;
        const bool on = enabled != 0;
        if (on && !now)
        {
            res = feature->SetEnabled(true);
            if (ADLX_FAILED(res)) return res;
        }
        res = setValue();
        if (ADLX_FAILED(res)) return res;
        return !on && now ? feature->SetEnabled(false) : ADLX_OK;
    }

    ADLX_RESULT NoValue() { return ADLX_OK; }

    ADLX_RESULT Gpu(int index, IADLXGPUPtr& gpu)
    {
        if (!g_gpus || index < 0 || static_cast<adlx_uint>(index) >= g_gpus->Size())
            return ADLX_INVALID_ARGS;
        return g_gpus->At(static_cast<adlx_uint>(index), &gpu);
    }

    ADLX_RESULT Fill(ADLX_RESULT rangeRes, const ADLX_IntRange& range, ADLX_RESULT currentRes, const adlx_int& current, Range* out)
    {
        if (ADLX_FAILED(rangeRes)) return rangeRes;
        if (ADLX_FAILED(currentRes)) return currentRes;
        out->min = range.minValue;
        out->max = range.maxValue;
        out->step = range.step > 0 ? range.step : 1;
        out->current = current;
        return ADLX_OK;
    }

    int Code(ADLX_RESULT res)
    {
        if (ADLX_SUCCEEDED(res)) return 0;
        return res == ADLX_NOT_SUPPORTED ? -1 : static_cast<int>(res);
    }

    class AutoTuningDone : public IADLXGPUAutoTuningCompleteListener
    {
    public:
        HANDLE done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        ~AutoTuningDone() { CloseHandle(done); }
        adlx_bool ADLX_STD_CALL OnGPUAutoTuningComplete(IADLXGPUAutoTuningCompleteEvent*) override
        {
            SetEvent(done);
            return true;
        }
    };
}

extern "C"
{
    static ADLX_RESULT impl_elynt_adlx_init()
    {
        ADLX_RESULT res = g_adlx.Initialize();
        if (ADLX_FAILED(res)) return res;
        IADLXSystem* system = g_adlx.GetSystemServices();
        res = system->GetGPUTuningServices(&g_tuning);
        if (ADLX_FAILED(res)) return res;
        return system->GetGPUs(&g_gpus);
    }

    __declspec(dllexport) void elynt_adlx_terminate()
    {
        if (g_3dChanges)
            g_3dChanges->Remove3DSettingsEventListener(&g_3dListener);
        g_3dChanges = nullptr;
        g_3d = nullptr;
        g_gpus = nullptr;
        g_tuning = nullptr;
        g_adlx.Terminate();
    }

    __declspec(dllexport) int elynt_adlx_gpu_count()
    {
        return g_gpus ? static_cast<int>(g_gpus->Size()) : 0;
    }

    static ADLX_RESULT impl_elynt_adlx_gpu_name(int index, char* buffer, int length)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        const char* name = nullptr;
        res = gpu->Name(&name);
        if (ADLX_FAILED(res)) return res;
        strncpy_s(buffer, length, name ? name : "AMD GPU", _TRUNCATE);
        return ADLX_OK;
    }

    static ADLX_RESULT impl_elynt_adlx_gpu_unique_id(int index, int* id)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        adlx_int value = 0;
        res = gpu->UniqueId(&value);
        *id = value;
        return res;
    }

    // Reads one control's driver-reported range and current value. Returns ADLX_NOT_SUPPORTED when the card lacks it.
    static ADLX_RESULT impl_elynt_adlx_read(int index, int control, Range* out)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        adlx_bool supported = false;
        IADLXInterfacePtr ifc;
        ADLX_IntRange range = {};
        adlx_int current = 0;

        switch (control)
        {
        case MinClock:
        case MaxClock:
        case Voltage:
        {
            res = g_tuning->IsSupportedManualGFXTuning(gpu, &supported);
            if (ADLX_FAILED(res) || !supported) return ADLX_NOT_SUPPORTED;
            res = g_tuning->GetManualGFXTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualGraphicsTuning2Ptr gfx(ifc); // RDNA2 and newer; older cards use frequency states
            if (!gfx) return ADLX_NOT_SUPPORTED;
            if (control == MinClock)
                return Fill(gfx->GetGPUMinFrequencyRange(&range), range, gfx->GetGPUMinFrequency(&current), current, out);
            if (control == MaxClock)
                return Fill(gfx->GetGPUMaxFrequencyRange(&range), range, gfx->GetGPUMaxFrequency(&current), current, out);
            return Fill(gfx->GetGPUVoltageRange(&range), range, gfx->GetGPUVoltage(&current), current, out);
        }
        case VramMaxClock:
        {
            res = g_tuning->IsSupportedManualVRAMTuning(gpu, &supported);
            if (ADLX_FAILED(res) || !supported) return ADLX_NOT_SUPPORTED;
            res = g_tuning->GetManualVRAMTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualVRAMTuning2Ptr vram(ifc);
            if (!vram) return ADLX_NOT_SUPPORTED;
            return Fill(vram->GetMaxVRAMFrequencyRange(&range), range, vram->GetMaxVRAMFrequency(&current), current, out);
        }
        case PowerLimit:
        {
            res = g_tuning->IsSupportedManualPowerTuning(gpu, &supported);
            if (ADLX_FAILED(res) || !supported) return ADLX_NOT_SUPPORTED;
            res = g_tuning->GetManualPowerTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualPowerTuningPtr power(ifc);
            if (!power) return ADLX_NOT_SUPPORTED;
            return Fill(power->GetPowerLimitRange(&range), range, power->GetPowerLimit(&current), current, out);
        }
        case FanSpeed:
        {
            res = g_tuning->IsSupportedManualFanTuning(gpu, &supported);
            if (ADLX_FAILED(res) || !supported) return ADLX_NOT_SUPPORTED;
            res = g_tuning->GetManualFanTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualFanTuningPtr fan(ifc);
            if (!fan) return ADLX_NOT_SUPPORTED;
            adlx_bool target = false;
            if (ADLX_FAILED(fan->IsSupportedTargetFanSpeed(&target)) || !target) return ADLX_NOT_SUPPORTED;
            return Fill(fan->GetTargetFanSpeedRange(&range), range, fan->GetTargetFanSpeed(&current), current, out);
        }
        default:
            return ADLX_INVALID_ARGS;
        }
    }

    static ADLX_RESULT impl_elynt_adlx_write(int index, int control, int value)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        IADLXInterfacePtr ifc;
        switch (control)
        {
        case MinClock:
        case MaxClock:
        case Voltage:
        {
            res = g_tuning->GetManualGFXTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualGraphicsTuning2Ptr gfx(ifc);
            if (!gfx) return ADLX_NOT_SUPPORTED;
            if (control == MinClock) return gfx->SetGPUMinFrequency(value);
            if (control == MaxClock) return gfx->SetGPUMaxFrequency(value);
            return gfx->SetGPUVoltage(value);
        }
        case VramMaxClock:
        {
            res = g_tuning->GetManualVRAMTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualVRAMTuning2Ptr vram(ifc);
            return vram ? vram->SetMaxVRAMFrequency(value) : ADLX_NOT_SUPPORTED;
        }
        case PowerLimit:
        {
            res = g_tuning->GetManualPowerTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualPowerTuningPtr power(ifc);
            return power ? power->SetPowerLimit(value) : ADLX_NOT_SUPPORTED;
        }
        case FanSpeed:
        {
            res = g_tuning->GetManualFanTuning(gpu, &ifc);
            if (ADLX_FAILED(res)) return res;
            IADLXManualFanTuningPtr fan(ifc);
            return fan ? fan->SetTargetFanSpeed(value) : ADLX_NOT_SUPPORTED;
        }
        default:
            return ADLX_INVALID_ARGS;
        }
    }

    static ADLX_RESULT impl_elynt_adlx_is_at_factory(int index, int* atFactory)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        adlx_bool value = false;
        res = g_tuning->IsAtFactory(gpu, &value);
        *atFactory = value ? 1 : 0;
        return res;
    }

    static ADLX_RESULT impl_elynt_adlx_reset(int index)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        return g_tuning->ResetToFactory(gpu);
    }

    static ADLX_RESULT impl_elynt_adlx_auto_supported(int index, int kind, int* supportedOut)
    {
        *supportedOut = 0;
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        adlx_bool supported = false;
        res = g_tuning->IsSupportedAutoTuning(gpu, &supported);
        if (ADLX_FAILED(res) || !supported) return ADLX_OK;
        IADLXInterfacePtr ifc;
        res = g_tuning->GetAutoTuning(gpu, &ifc);
        if (ADLX_FAILED(res)) return res;
        IADLXGPUAutoTuningPtr autoTuning(ifc);
        if (!autoTuning) return ADLX_OK;
        if (kind == OverclockGpu) res = autoTuning->IsSupportedOverclockGPU(&supported);
        else if (kind == UndervoltGpu) res = autoTuning->IsSupportedUndervoltGPU(&supported);
        else if (kind == OverclockVram) res = autoTuning->IsSupportedOverclockVRAM(&supported);
        else return ADLX_INVALID_ARGS;
        *supportedOut = ADLX_SUCCEEDED(res) && supported ? 1 : 0;
        return ADLX_OK;
    }

    // Starts the driver's auto tuning and waits for it to finish, up to timeoutMs.
    static ADLX_RESULT impl_elynt_adlx_auto(int index, int kind, int timeoutMs)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        IADLXInterfacePtr ifc;
        res = g_tuning->GetAutoTuning(gpu, &ifc);
        if (ADLX_FAILED(res)) return res;
        IADLXGPUAutoTuningPtr autoTuning(ifc);
        if (!autoTuning) return ADLX_NOT_SUPPORTED;

        AutoTuningDone listener;
        if (kind == OverclockGpu) res = autoTuning->StartOverclockGPU(&listener);
        else if (kind == UndervoltGpu) res = autoTuning->StartUndervoltGPU(&listener);
        else if (kind == OverclockVram) res = autoTuning->StartOverclockVRAM(&listener);
        else return ADLX_INVALID_ARGS;
        if (ADLX_FAILED(res)) return res;
        return WaitForSingleObject(listener.done, static_cast<DWORD>(timeoutMs)) == WAIT_OBJECT_0 ? ADLX_OK : ADLX_FAIL;
    }

    // Reads whether the GPU is a graphics card (not the processor's own graphics) and its Smart Access Memory.
    // Smart Access Memory is only read: AMD deprecated SetEnabled and says to change it in the BIOS.
    static ADLX_RESULT impl_elynt_adlx_gpu_links(int index, Links* out)
    {
        out->discrete = 0;
        out->sam = 0;
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        ADLX_GPU_TYPE type = GPUTYPE_UNDEFINED;
        res = gpu->Type(&type);
        if (ADLX_FAILED(res)) return res;
        out->discrete = type == GPUTYPE_DISCRETE ? 1 : 0;

        IADLXGPUTuningServices1Ptr tuning1(g_tuning);
        if (!tuning1) return ADLX_OK; // an older driver: Smart Access Memory stays unknown
        IADLXSmartAccessMemoryPtr sam;
        if (ADLX_FAILED(tuning1->GetSmartAccessMemory(gpu, &sam)) || !sam) return ADLX_OK;
        adlx_bool supported = false;
        if (ADLX_FAILED(sam->IsSupported(&supported))) return ADLX_OK;
        if (!supported)
        {
            out->sam = 3;
            return ADLX_OK;
        }
        adlx_bool enabled = false;
        if (ADLX_SUCCEEDED(sam->IsEnabled(&enabled)))
            out->sam = enabled ? 1 : 2;
        return ADLX_OK;
    }

    // The GPU's temperatures, clock and usage from ADLX's performance monitoring, with the tops of its temperature ranges,
    // for the checks during a game. ADLX gives no reason for a slowdown, so the service judges heat from these.
    static ADLX_RESULT impl_elynt_adlx_gpu_speed(int index, Speed* out)
    {
        out->temperature = out->hotspot = out->temperatureMax = out->hotspotMax = out->usage = -1;
        out->clockMhz = -1;
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        IADLXPerformanceMonitoringServicesPtr perf;
        res = g_adlx.GetSystemServices()->GetPerformanceMonitoringServices(&perf);
        if (ADLX_FAILED(res)) return res;

        IADLXGPUMetricsSupportPtr support;
        if (ADLX_SUCCEEDED(perf->GetSupportedGPUMetrics(gpu, &support)) && support)
        {
            adlx_bool supported = false;
            adlx_int min = 0, max = 0;
            if (ADLX_SUCCEEDED(support->IsSupportedGPUTemperature(&supported)) && supported &&
                ADLX_SUCCEEDED(support->GetGPUTemperatureRange(&min, &max)))
                out->temperatureMax = max;
            supported = false;
            if (ADLX_SUCCEEDED(support->IsSupportedGPUHotspotTemperature(&supported)) && supported &&
                ADLX_SUCCEEDED(support->GetGPUHotspotTemperatureRange(&min, &max)))
                out->hotspotMax = max;
        }

        IADLXGPUMetricsPtr metrics;
        res = perf->GetCurrentGPUMetrics(gpu, &metrics);
        if (ADLX_FAILED(res)) return res;
        adlx_double value = 0;
        if (ADLX_SUCCEEDED(metrics->GPUTemperature(&value))) out->temperature = value;
        if (ADLX_SUCCEEDED(metrics->GPUHotspotTemperature(&value))) out->hotspot = value;
        if (ADLX_SUCCEEDED(metrics->GPUUsage(&value))) out->usage = value;
        adlx_int clock = 0;
        if (ADLX_SUCCEEDED(metrics->GPUClockSpeed(&clock))) out->clockMhz = clock;
        return ADLX_OK;
    }

    // The GPU's Plug and Play instance id, for reading its PCIe links from Windows.
    static ADLX_RESULT impl_elynt_adlx_gpu_pnp(int index, char* buffer, int length)
    {
        IADLXGPUPtr gpu;
        ADLX_RESULT res = Gpu(index, gpu);
        if (ADLX_FAILED(res)) return res;
        const char* pnp = nullptr;
        res = gpu->PNPString(&pnp);
        if (ADLX_FAILED(res)) return res;
        strncpy_s(buffer, length, pnp ? pnp : "", _TRUNCATE);
        return ADLX_OK;
    }

    // Reads one 3D setting on the GPU Gpu3d picks. A setting the GPU lacks reads with supported 0.
    static ADLX_RESULT impl_elynt_adlx_3d_get(int kind, Setting3d* out)
    {
        out->supported = 0;
        out->enabled = 0;
        out->value = 0;
        ADLX_RESULT res = Services3d();
        if (ADLX_FAILED(res)) return res;
        IADLXGPUPtr gpu;
        res = Gpu3d(gpu);
        if (ADLX_FAILED(res)) return res;
        switch (kind)
        {
        case AntiLag:
        {
            IADLX3DAntiLagPtr antiLag;
            res = g_3d->GetAntiLag(gpu, &antiLag);
            if (ADLX_FAILED(res)) return res;
            res = ReadSwitch(antiLag, out);
            if (ADLX_FAILED(res) || !out->supported) return res;
            IADLX3DAntiLag1Ptr leveled(antiLag); // a driver without levels has only the original Anti-Lag
            ADLX_ANTILAG_STATE level = ANTILAG;
            if (leveled && ADLX_FAILED(res = leveled->GetLevel(&level))) return res;
            out->value = level;
            return ADLX_OK;
        }
        case Chill:
        {
            IADLX3DChillPtr chill;
            res = g_3d->GetChill(gpu, &chill);
            return ADLX_FAILED(res) ? res : ReadSwitch(chill, out);
        }
        case Boost:
        {
            IADLX3DBoostPtr boost;
            res = g_3d->GetBoost(gpu, &boost);
            return ADLX_FAILED(res) ? res : ReadSwitch(boost, out);
        }
        case EnhancedSync:
        {
            IADLX3DEnhancedSyncPtr enhancedSync;
            res = g_3d->GetEnhancedSync(gpu, &enhancedSync);
            return ADLX_FAILED(res) ? res : ReadSwitch(enhancedSync, out);
        }
        case WaitForVerticalRefresh:
        {
            IADLX3DWaitForVerticalRefreshPtr vsync;
            res = g_3d->GetWaitForVerticalRefresh(gpu, &vsync);
            if (ADLX_FAILED(res)) return res;
            res = ReadSwitch(vsync, out);
            if (ADLX_FAILED(res) || !out->supported) return res;
            ADLX_WAIT_FOR_VERTICAL_REFRESH_MODE mode = WFVR_OFF_UNLESS_APP_SPECIFIES;
            res = vsync->GetMode(&mode);
            out->value = mode;
            return res;
        }
        case FrameRateTargetControl:
        {
            IADLX3DFrameRateTargetControlPtr frtc;
            res = g_3d->GetFrameRateTargetControl(gpu, &frtc);
            if (ADLX_FAILED(res)) return res;
            res = ReadSwitch(frtc, out);
            if (ADLX_FAILED(res) || !out->supported) return res;
            adlx_int fps = 0;
            res = frtc->GetFPS(&fps);
            out->value = fps;
            return res;
        }
        default:
            return ADLX_INVALID_ARGS;
        }
    }

    // Sets one 3D setting's own value and switch. Wait for Vertical Refresh takes only its mode: the driver works out
    // its switch. Turning a feature on makes the driver switch off the ones that can't be on with it.
    static ADLX_RESULT impl_elynt_adlx_3d_set(int kind, int enabled, int value)
    {
        ADLX_RESULT res = Services3d();
        if (ADLX_FAILED(res)) return res;
        IADLXGPUPtr gpu;
        res = Gpu3d(gpu);
        if (ADLX_FAILED(res)) return res;
        switch (kind)
        {
        case AntiLag:
        {
            IADLX3DAntiLagPtr antiLag;
            res = g_3d->GetAntiLag(gpu, &antiLag);
            if (ADLX_FAILED(res)) return res;
            IADLX3DAntiLag1Ptr leveled(antiLag);
            return SetSwitch(antiLag, enabled, [&]() -> ADLX_RESULT
            {
                if (!leveled) return value == ANTILAG ? ADLX_OK : ADLX_NOT_SUPPORTED;
                ADLX_ANTILAG_STATE level = ANTILAG;
                ADLX_RESULT read = leveled->GetLevel(&level);
                if (ADLX_FAILED(read)) return read;
                return level == value ? ADLX_OK : leveled->SetLevel(static_cast<ADLX_ANTILAG_STATE>(value));
            });
        }
        case Chill:
        {
            IADLX3DChillPtr chill;
            res = g_3d->GetChill(gpu, &chill);
            return ADLX_FAILED(res) ? res : SetSwitch(chill, enabled, NoValue);
        }
        case Boost:
        {
            IADLX3DBoostPtr boost;
            res = g_3d->GetBoost(gpu, &boost);
            return ADLX_FAILED(res) ? res : SetSwitch(boost, enabled, NoValue);
        }
        case EnhancedSync:
        {
            IADLX3DEnhancedSyncPtr enhancedSync;
            res = g_3d->GetEnhancedSync(gpu, &enhancedSync);
            return ADLX_FAILED(res) ? res : SetSwitch(enhancedSync, enabled, NoValue);
        }
        case WaitForVerticalRefresh:
        {
            IADLX3DWaitForVerticalRefreshPtr vsync;
            res = g_3d->GetWaitForVerticalRefresh(gpu, &vsync);
            if (ADLX_FAILED(res)) return res;
            ADLX_WAIT_FOR_VERTICAL_REFRESH_MODE mode = WFVR_OFF_UNLESS_APP_SPECIFIES;
            res = vsync->GetMode(&mode);
            if (ADLX_FAILED(res)) return res;
            return mode == value ? ADLX_OK : vsync->SetMode(static_cast<ADLX_WAIT_FOR_VERTICAL_REFRESH_MODE>(value));
        }
        case FrameRateTargetControl:
        {
            IADLX3DFrameRateTargetControlPtr frtc;
            res = g_3d->GetFrameRateTargetControl(gpu, &frtc);
            if (ADLX_FAILED(res)) return res;
            return SetSwitch(frtc, enabled, [&]() -> ADLX_RESULT
            {
                adlx_int fps = 0;
                ADLX_RESULT read = frtc->GetFPS(&fps);
                if (ADLX_FAILED(read)) return read;
                return fps == value ? ADLX_OK : frtc->SetFPS(value);
            });
        }
        default:
            return ADLX_INVALID_ARGS;
        }
    }

    // How many times ADLX's 3D settings-changed event has fired since the bridge first opened the 3D settings.
    static ADLX_RESULT impl_elynt_adlx_3d_changes(long long* count)
    {
        *count = 0;
        ADLX_RESULT res = Services3d();
        if (ADLX_FAILED(res)) return res;
        *count = g_3dChangeCount.load();
        return ADLX_OK;
    }

    // Exported entry points: 0 on success, -1 when the card or driver doesn't support it, otherwise the ADLX_RESULT.
    __declspec(dllexport) int elynt_adlx_init() { return Code(impl_elynt_adlx_init()); }
    __declspec(dllexport) int elynt_adlx_gpu_name(int index, char* buffer, int length) { return Code(impl_elynt_adlx_gpu_name(index, buffer, length)); }
    __declspec(dllexport) int elynt_adlx_gpu_unique_id(int index, int* id) { return Code(impl_elynt_adlx_gpu_unique_id(index, id)); }
    __declspec(dllexport) int elynt_adlx_read(int index, int control, Range* out) { return Code(impl_elynt_adlx_read(index, control, out)); }
    __declspec(dllexport) int elynt_adlx_write(int index, int control, int value) { return Code(impl_elynt_adlx_write(index, control, value)); }
    __declspec(dllexport) int elynt_adlx_is_at_factory(int index, int* atFactory) { return Code(impl_elynt_adlx_is_at_factory(index, atFactory)); }
    __declspec(dllexport) int elynt_adlx_reset(int index) { return Code(impl_elynt_adlx_reset(index)); }
    __declspec(dllexport) int elynt_adlx_auto_supported(int index, int kind, int* supportedOut) { return Code(impl_elynt_adlx_auto_supported(index, kind, supportedOut)); }
    __declspec(dllexport) int elynt_adlx_auto(int index, int kind, int timeoutMs) { return Code(impl_elynt_adlx_auto(index, kind, timeoutMs)); }
    __declspec(dllexport) int elynt_adlx_gpu_links(int index, Links* out) { return Code(impl_elynt_adlx_gpu_links(index, out)); }
    __declspec(dllexport) int elynt_adlx_gpu_pnp(int index, char* buffer, int length) { return Code(impl_elynt_adlx_gpu_pnp(index, buffer, length)); }
    __declspec(dllexport) int elynt_adlx_gpu_speed(int index, Speed* out) { return Code(impl_elynt_adlx_gpu_speed(index, out)); }
    __declspec(dllexport) int elynt_adlx_3d_get(int kind, Setting3d* out) { return Code(impl_elynt_adlx_3d_get(kind, out)); }
    __declspec(dllexport) int elynt_adlx_3d_set(int kind, int enabled, int value) { return Code(impl_elynt_adlx_3d_set(kind, enabled, value)); }
    __declspec(dllexport) int elynt_adlx_3d_changes(long long* count) { return Code(impl_elynt_adlx_3d_changes(count)); }
}
