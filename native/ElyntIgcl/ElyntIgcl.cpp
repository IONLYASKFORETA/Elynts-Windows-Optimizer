// A thin, flat C bridge from the service to Intel IGCL (Intel Graphics Control Library) GPU tuning. The service
// P/Invokes these functions (src/Elynt.Windows/IgclGpuTuning.cs); the ABI is ours, so IGCL's structs and versioning
// never cross into C#.
//
// Build (x64 Native Tools prompt, with https://github.com/intel/drivers.gpu.control-library checked out at %IGCL%):
//   cl /nologo /O2 /EHsc /LD /std:c++17 /I"%IGCL%\include" ElyntIgcl.cpp "%IGCL%\Source\cApiWrapper.cpp" ^
//      /Fe:elynt_igcl.dll
// and put elynt_igcl.dll next to Elynt.Service.exe. IGCL itself (ControlLib.dll) ships with the Intel driver.
// Intel's licence allows redistributing the Control API software and headers solely for use on Intel platforms,
// with its notice kept.
//
// Controls: 0 GPU frequency offset, 1 GPU max voltage offset, 2 sustained power limit, 3 temperature limit, all
// through the V2 calls in the units ctlOverclockGetProperties reports. Every function returns 0 on success, -1 when
// not supported, or another ctl_result_t error code. Nothing here is verified on real hardware yet.
//
// Driver settings (src/Elynt.Windows/Igcl3dFeatures.cs): the elynt_igcl_3d_* functions list, read and set IGCL's 3D
// features on one Intel graphics adapter, the card if there is one, else the processor's own graphics. A game is
// named by its .exe file name; an empty or null name means all games. Each value is one whole number: a bool 0 or 1,
// an int32 or uint32 its value (0 when off), an enum its value, Endurance Gaming its control plus its mode times 256,
// and Adaptive Sync Plus its adaptive balance, 0 or 1 (Windows decides adaptive sync itself).

// Empty, so the IGCL wrapper's ctl* functions stay private to this DLL; only the elynt_igcl_* functions are exported.
#define CTL_APIEXPORT
#include <windows.h>
#include "igcl_api.h"

#include <cstring>
#include <string>
#include <vector>

namespace
{
    ctl_api_handle_t g_api = nullptr;
    std::vector<ctl_device_adapter_handle_t> g_gpus;
    // Every Intel graphics adapter, tunable or not, for the driver settings; a card comes before built-in graphics.
    std::vector<ctl_device_adapter_handle_t> g_graphics;
    // The 3D features as last listed, so a read or set knows each value's type without listing them again.
    std::vector<ctl_3d_feature_details_t> g_features3d;

    enum Control { FrequencyOffset = 0, VoltageOffset = 1, PowerLimit = 2, TemperatureLimit = 3 };

    // For the PC checks: Resizable BAR as the driver reports it, and the fastest link the card itself supports
    // (gen and width are -1 when the driver doesn't say).
    struct Pci
    {
        int barSupported;
        int barEnabled;
        int gen;
        int width;
    };

    // For the checks during a game: the GPU's actual clock in MHz (-1 when the driver doesn't say), IGCL's throttle
    // reasons for that clock (ctl_freq_throttle_reason_flags_t, 0 when none or unknown), and the GPU's temperature in
    // degrees C (-1000 when the driver doesn't say).
    struct Speed
    {
        double actualMhz;
        unsigned int throttleReasons;
        double temperatureC;
    };

    // For the driver settings: one 3D feature as the driver reports it. carried is 1 when its value fits the one
    // whole number elynt_igcl_3d_get and elynt_igcl_3d_set carry.
    struct Feature3d
    {
        int feature;
        int perApp;
        int liveChange;
        int carried;
    };

    struct ControlInfo
    {
        int supported;
        int units;
        double min;
        double max;
        double step;
        double defaultValue;
    };

    int Code(ctl_result_t res)
    {
        if (res == CTL_RESULT_SUCCESS) return 0;
        return res == CTL_RESULT_ERROR_UNSUPPORTED_FEATURE ? -1 : static_cast<int>(res);
    }

    ctl_device_adapter_handle_t Gpu(int index)
    {
        return index >= 0 && static_cast<size_t>(index) < g_gpus.size() ? g_gpus[index] : nullptr;
    }

    ctl_result_t Properties(ctl_device_adapter_handle_t gpu, ctl_oc_properties_t& props)
    {
        std::memset(&props, 0, sizeof(props));
        props.Size = sizeof(props);
        props.Version = 1;
        return ctlOverclockGetProperties(gpu, &props);
    }

    ctl_device_adapter_handle_t Graphics()
    {
        return g_graphics.empty() ? nullptr : g_graphics.front();
    }

    ctl_result_t Features3d(ctl_device_adapter_handle_t gpu, std::vector<ctl_3d_feature_details_t>& out)
    {
        ctl_3d_feature_caps_t caps;
        std::memset(&caps, 0, sizeof(caps));
        caps.Size = sizeof(caps);
        ctl_result_t res = ctlGetSupported3DCapabilities(gpu, &caps);
        if (res != CTL_RESULT_SUCCESS) return res;
        out.assign(caps.NumSupportedFeatures, ctl_3d_feature_details_t{});
        if (out.empty()) return CTL_RESULT_SUCCESS;
        caps.pFeatureDetails = out.data();
        res = ctlGetSupported3DCapabilities(gpu, &caps);
        out.resize(caps.NumSupportedFeatures < out.size() ? caps.NumSupportedFeatures : out.size());
        return res;
    }

    // Endurance Gaming and Adaptive Sync Plus are carried only in the structures Intel's sample uses; a driver that
    // reports them another way leaves them out rather than have a value read the wrong way.
    bool Carried(const ctl_3d_feature_details_t& details)
    {
        if (details.FeatureType == CTL_3D_FEATURE_LIVE_STATE) return false;
        if (details.FeatureType == CTL_3D_FEATURE_ENDURANCE_GAMING || details.FeatureType == CTL_3D_FEATURE_ADAPTIVE_SYNC_PLUS)
            return details.ValueType == CTL_PROPERTY_VALUE_TYPE_CUSTOM;
        switch (details.ValueType)
        {
        case CTL_PROPERTY_VALUE_TYPE_BOOL:
        case CTL_PROPERTY_VALUE_TYPE_INT32:
        case CTL_PROPERTY_VALUE_TYPE_UINT32:
        case CTL_PROPERTY_VALUE_TYPE_ENUM:
            return true;
        default:
            return false;
        }
    }

    // Reads (set false) or sets one 3D feature for all games (app null or empty) or one game, as one whole number.
    ctl_result_t GetSet3d(int feature, const char* app, bool set, uint32_t* value)
    {
        auto gpu = Graphics();
        if (!gpu) return CTL_RESULT_ERROR_INVALID_NULL_HANDLE;
        auto find = [feature]() -> const ctl_3d_feature_details_t* {
            for (const auto& one : g_features3d)
                if (one.FeatureType == feature) return &one;
            return nullptr;
        };
        ctl_result_t res = CTL_RESULT_SUCCESS;
        if (!find())
        {
            res = Features3d(gpu, g_features3d);
            if (res != CTL_RESULT_SUCCESS) return res;
        }
        const ctl_3d_feature_details_t* details = find();
        if (!details || !Carried(*details)) return CTL_RESULT_ERROR_UNSUPPORTED_FEATURE;

        std::string name = app ? app : "";
        if (name.size() > 127) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        std::vector<char> nameBuffer(name.begin(), name.end());
        nameBuffer.push_back('\0');

        ctl_endurance_gaming_t endurance{};
        ctl_adaptivesync_getset_t adaptiveSync{};
        ctl_3d_feature_getset_t getset;
        std::memset(&getset, 0, sizeof(getset));
        getset.Size = sizeof(getset);
        getset.FeatureType = static_cast<ctl_3d_feature_t>(feature);
        if (!name.empty())
        {
            getset.ApplicationName = nameBuffer.data();
            getset.ApplicationNameLength = static_cast<int8_t>(name.size());
        }
        getset.ValueType = details->ValueType;
        if (feature == CTL_3D_FEATURE_ENDURANCE_GAMING)
        {
            getset.pCustomValue = &endurance;
            getset.CustomValueSize = sizeof(endurance);
        }
        else if (feature == CTL_3D_FEATURE_ADAPTIVE_SYNC_PLUS)
        {
            getset.pCustomValue = &adaptiveSync;
            getset.CustomValueSize = sizeof(adaptiveSync);
        }

        // Read first: a set only changes what the value carries, and a custom structure keeps its other fields.
        getset.bSet = false;
        res = ctlGetSet3DFeature(gpu, &getset);
        if (res != CTL_RESULT_SUCCESS) return res;
        if (!set)
        {
            switch (details->ValueType)
            {
            case CTL_PROPERTY_VALUE_TYPE_BOOL: *value = getset.Value.BoolType.Enable ? 1 : 0; break;
            case CTL_PROPERTY_VALUE_TYPE_INT32: *value = getset.Value.IntType.Enable ? static_cast<uint32_t>(getset.Value.IntType.Value) : 0; break;
            case CTL_PROPERTY_VALUE_TYPE_UINT32: *value = getset.Value.UIntType.Enable ? getset.Value.UIntType.Value : 0; break;
            case CTL_PROPERTY_VALUE_TYPE_ENUM: *value = getset.Value.EnumType.EnableType; break;
            default:
                *value = feature == CTL_3D_FEATURE_ENDURANCE_GAMING
                    ? static_cast<uint32_t>(endurance.EGControl) | static_cast<uint32_t>(endurance.EGMode) << 8
                    : (adaptiveSync.AdaptiveBalance ? 1 : 0);
                break;
            }
            return CTL_RESULT_SUCCESS;
        }

        switch (details->ValueType)
        {
        case CTL_PROPERTY_VALUE_TYPE_BOOL: getset.Value.BoolType.Enable = *value != 0; break;
        case CTL_PROPERTY_VALUE_TYPE_INT32:
            getset.Value.IntType.Enable = *value != 0;
            getset.Value.IntType.Value = static_cast<int32_t>(*value);
            break;
        case CTL_PROPERTY_VALUE_TYPE_UINT32:
            getset.Value.UIntType.Enable = *value != 0;
            getset.Value.UIntType.Value = *value;
            break;
        case CTL_PROPERTY_VALUE_TYPE_ENUM: getset.Value.EnumType.EnableType = *value; break;
        default:
            if (feature == CTL_3D_FEATURE_ENDURANCE_GAMING)
            {
                endurance.EGControl = static_cast<ctl_3d_endurance_gaming_control_t>(*value & 0xFF);
                endurance.EGMode = static_cast<ctl_3d_endurance_gaming_mode_t>((*value >> 8) & 0xFF);
            }
            else
            {
                adaptiveSync.AdaptiveBalance = *value != 0;
            }
            break;
        }
        getset.bSet = true;
        return ctlGetSet3DFeature(gpu, &getset);
    }
}

extern "C"
{
    __declspec(dllexport) int elynt_igcl_init()
    {
        ctl_init_args_t args;
        std::memset(&args, 0, sizeof(args));
        args.Size = sizeof(args);
        args.AppVersion = CTL_IMPL_VERSION;
        args.flags = 0;
        ctl_result_t res = ctlInit(&args, &g_api);
        if (res != CTL_RESULT_SUCCESS) return Code(res);

        uint32_t count = 0;
        res = ctlEnumerateDevices(g_api, &count, nullptr);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        std::vector<ctl_device_adapter_handle_t> all(count);
        if (count > 0)
        {
            res = ctlEnumerateDevices(g_api, &count, all.data());
            if (res != CTL_RESULT_SUCCESS) return Code(res);
        }

        // Keep only Intel graphics adapters that support overclocking at all; every Intel one for the driver settings.
        g_gpus.clear();
        g_graphics.clear();
        std::vector<ctl_device_adapter_handle_t> builtIn;
        for (auto gpu : all)
        {
            LUID luid{};
            ctl_device_adapter_properties_t props;
            std::memset(&props, 0, sizeof(props));
            props.Size = sizeof(props);
            props.pDeviceID = &luid;
            props.device_id_size = sizeof(luid);
            if (ctlGetDeviceProperties(gpu, &props) != CTL_RESULT_SUCCESS) continue;
            if (props.device_type != CTL_DEVICE_TYPE_GRAPHICS || props.pci_vendor_id != 0x8086) continue;
            (props.graphics_adapter_properties & CTL_ADAPTER_PROPERTIES_FLAG_INTEGRATED ? builtIn : g_graphics).push_back(gpu);
            ctl_oc_properties_t oc;
            if (Properties(gpu, oc) != CTL_RESULT_SUCCESS || !oc.bSupported) continue;
            g_gpus.push_back(gpu);
        }
        g_graphics.insert(g_graphics.end(), builtIn.begin(), builtIn.end());
        return 0;
    }

    __declspec(dllexport) void elynt_igcl_terminate()
    {
        g_gpus.clear();
        g_graphics.clear();
        g_features3d.clear();
        if (g_api) ctlClose(g_api);
        g_api = nullptr;
    }

    __declspec(dllexport) int elynt_igcl_gpu_count()
    {
        return static_cast<int>(g_gpus.size());
    }

    __declspec(dllexport) int elynt_igcl_gpu_name(int index, char* buffer, int length)
    {
        auto gpu = Gpu(index);
        if (!gpu || !buffer || length <= 0) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        LUID luid{};
        ctl_device_adapter_properties_t props;
        std::memset(&props, 0, sizeof(props));
        props.Size = sizeof(props);
        props.pDeviceID = &luid;
        props.device_id_size = sizeof(luid);
        ctl_result_t res = ctlGetDeviceProperties(gpu, &props);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        strncpy_s(buffer, length, props.name, _TRUNCATE);
        return 0;
    }

    __declspec(dllexport) int elynt_igcl_gpu_luid(int index, long long* luidOut)
    {
        auto gpu = Gpu(index);
        if (!gpu || !luidOut) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        LUID luid{};
        ctl_device_adapter_properties_t props;
        std::memset(&props, 0, sizeof(props));
        props.Size = sizeof(props);
        props.pDeviceID = &luid;
        props.device_id_size = sizeof(luid);
        ctl_result_t res = ctlGetDeviceProperties(gpu, &props);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        *luidOut = (static_cast<long long>(luid.HighPart) << 32) | luid.LowPart;
        return 0;
    }

    __declspec(dllexport) int elynt_igcl_control_info(int index, int control, ControlInfo* out)
    {
        auto gpu = Gpu(index);
        if (!gpu || !out) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        ctl_oc_properties_t props;
        ctl_result_t res = Properties(gpu, props);
        if (res != CTL_RESULT_SUCCESS) return Code(res);

        const ctl_oc_control_info_t* info = nullptr;
        switch (control)
        {
        case FrequencyOffset: info = &props.gpuFrequencyOffset; break;
        case VoltageOffset: info = &props.gpuVoltageOffset; break;
        case PowerLimit: info = &props.powerLimit; break;
        case TemperatureLimit: info = &props.temperatureLimit; break;
        default: return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        }
        out->supported = info->bSupported ? 1 : 0;
        out->units = static_cast<int>(info->units);
        out->min = info->min;
        out->max = info->max;
        out->step = info->step;
        out->defaultValue = info->Default;
        return 0;
    }

    __declspec(dllexport) int elynt_igcl_read(int index, int control, double* value)
    {
        auto gpu = Gpu(index);
        if (!gpu || !value) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        switch (control)
        {
        case FrequencyOffset: return Code(ctlOverclockGpuFrequencyOffsetGetV2(gpu, value));
        case VoltageOffset: return Code(ctlOverclockGpuMaxVoltageOffsetGetV2(gpu, value));
        case PowerLimit: return Code(ctlOverclockPowerLimitGetV2(gpu, value));
        case TemperatureLimit: return Code(ctlOverclockTemperatureLimitGetV2(gpu, value));
        default: return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        }
    }

    __declspec(dllexport) int elynt_igcl_write(int index, int control, double value)
    {
        auto gpu = Gpu(index);
        if (!gpu) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        switch (control)
        {
        case FrequencyOffset: return Code(ctlOverclockGpuFrequencyOffsetSetV2(gpu, value));
        case VoltageOffset: return Code(ctlOverclockGpuMaxVoltageOffsetSetV2(gpu, value));
        case PowerLimit: return Code(ctlOverclockPowerLimitSetV2(gpu, value));
        case TemperatureLimit: return Code(ctlOverclockTemperatureLimitSetV2(gpu, value));
        default: return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        }
    }

    // Call only after the user accepted the app's warning; IGCL forgets it when this process ends.
    __declspec(dllexport) int elynt_igcl_waiver(int index)
    {
        auto gpu = Gpu(index);
        if (!gpu) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        return Code(ctlOverclockWaiverSet(gpu));
    }

    // Only reads. The GPUs listed are the ones that support tuning, which leaves out the processor's own graphics.
    __declspec(dllexport) int elynt_igcl_pci(int index, Pci* out)
    {
        auto gpu = Gpu(index);
        if (!gpu || !out) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        ctl_pci_properties_t props;
        std::memset(&props, 0, sizeof(props));
        props.Size = sizeof(props);
        ctl_result_t res = ctlPciGetProperties(gpu, &props);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        out->barSupported = props.resizable_bar_supported ? 1 : 0;
        out->barEnabled = props.resizable_bar_enabled ? 1 : 0;
        out->gen = props.maxSpeed.gen;
        out->width = props.maxSpeed.width;
        return 0;
    }

    // Only reads, for the checks during a game: the GPU frequency domain's state and the GPU temperature sensor.
    __declspec(dllexport) int elynt_igcl_speed(int index, Speed* out)
    {
        auto gpu = Gpu(index);
        if (!gpu || !out) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        out->actualMhz = -1;
        out->throttleReasons = 0;
        out->temperatureC = -1000;

        uint32_t count = 0;
        ctl_result_t res = ctlEnumFrequencyDomains(gpu, &count, nullptr);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        std::vector<ctl_freq_handle_t> domains(count);
        res = ctlEnumFrequencyDomains(gpu, &count, domains.data());
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        for (uint32_t i = 0; i < count; i++)
        {
            ctl_freq_properties_t props;
            std::memset(&props, 0, sizeof(props));
            props.Size = sizeof(props);
            if (ctlFrequencyGetProperties(domains[i], &props) != CTL_RESULT_SUCCESS || props.type != CTL_FREQ_DOMAIN_GPU) continue;
            ctl_freq_state_t state;
            std::memset(&state, 0, sizeof(state));
            state.Size = sizeof(state);
            res = ctlFrequencyGetState(domains[i], &state);
            if (res != CTL_RESULT_SUCCESS) return Code(res);
            out->actualMhz = state.actual;
            out->throttleReasons = static_cast<unsigned int>(state.throttleReasons);
            break;
        }

        // The temperature is a bonus: a driver without a GPU sensor still gives the throttle reasons.
        count = 0;
        if (ctlEnumTemperatureSensors(gpu, &count, nullptr) != CTL_RESULT_SUCCESS || count == 0) return 0;
        std::vector<ctl_temp_handle_t> sensors(count);
        if (ctlEnumTemperatureSensors(gpu, &count, sensors.data()) != CTL_RESULT_SUCCESS) return 0;
        for (uint32_t i = 0; i < count; i++)
        {
            ctl_temp_properties_t props;
            std::memset(&props, 0, sizeof(props));
            props.Size = sizeof(props);
            if (ctlTemperatureGetProperties(sensors[i], &props) != CTL_RESULT_SUCCESS || props.type != CTL_TEMP_SENSORS_GPU) continue;
            double temperature = 0;
            if (ctlTemperatureGetState(sensors[i], &temperature) == CTL_RESULT_SUCCESS) out->temperatureC = temperature;
            break;
        }
        return 0;
    }

    // Driver settings: the 3D features this PC's Intel driver offers, up to capacity of them, and how many in count.
    __declspec(dllexport) int elynt_igcl_3d_features(Feature3d* out, int capacity, int* count)
    {
        if (!out || !count || capacity < 0) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        auto gpu = Graphics();
        if (!gpu) return CTL_RESULT_ERROR_INVALID_NULL_HANDLE;
        ctl_result_t res = Features3d(gpu, g_features3d);
        if (res != CTL_RESULT_SUCCESS) return Code(res);
        *count = 0;
        for (const auto& details : g_features3d)
        {
            if (*count >= capacity) break;
            out[*count].feature = static_cast<int>(details.FeatureType);
            out[*count].perApp = details.PerAppSupport ? 1 : 0;
            out[*count].liveChange = (details.FeatureMiscSupport & CTL_3D_FEATURE_MISC_FLAG_LIVE_CHANGE) ? 1 : 0;
            out[*count].carried = Carried(details) ? 1 : 0;
            ++*count;
        }
        return 0;
    }

    __declspec(dllexport) int elynt_igcl_3d_get(int feature, const char* app, uint32_t* value)
    {
        if (!value) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        return Code(GetSet3d(feature, app, false, value));
    }

    __declspec(dllexport) int elynt_igcl_3d_set(int feature, const char* app, uint32_t value)
    {
        return Code(GetSet3d(feature, app, true, &value));
    }

    __declspec(dllexport) int elynt_igcl_reset(int index)
    {
        auto gpu = Gpu(index);
        if (!gpu) return CTL_RESULT_ERROR_INVALID_ARGUMENT;
        return Code(ctlOverclockResetToDefault(gpu));
    }
}
