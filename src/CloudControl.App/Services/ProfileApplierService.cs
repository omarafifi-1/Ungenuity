using System.IO;
using CloudControl.Core.Capabilities;
using CloudControl.Core.Interfaces;
using CloudControl.Core.Models;

namespace CloudControl.App.Services;

public sealed class ProfileApplierService : IProfileApplierService
{
    private readonly IDspConfigWriter _dspConfigWriter;
    private readonly ISpatialAudioService _spatialAudioService;

    public ProfileApplierService(
        IDspConfigWriter dspConfigWriter,
        ISpatialAudioService spatialAudioService)
    {
        _dspConfigWriter = dspConfigWriter ?? throw new ArgumentNullException(nameof(dspConfigWriter));
        _spatialAudioService = spatialAudioService ?? throw new ArgumentNullException(nameof(spatialAudioService));
    }

    public async Task<ProfileApplyResult> ApplyProfileAsync(
        UserProfile profile,
        IHeadsetDriver? driver,
        bool eqBypassed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        UserProfile effectiveProfile = eqBypassed
            ? profile with { EqProfile = EqProfile.CreateFlat(profile.EqProfile.Name) }
            : profile;

        bool dspSucceeded = true;
        string? dspError = null;
        try
        {
            await _dspConfigWriter.ApplyProfileAsync(effectiveProfile, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            dspSucceeded = false;
            dspError = ex.Message;
        }

        SpatialSwitchResult spatialResult = await _spatialAudioService
            .SetModeAsync(effectiveProfile.SpatialMode, cancellationToken)
            .ConfigureAwait(false);

        HardwareApplyResult hardwareResult = await ApplyHardwareStateAsync(
            driver,
            effectiveProfile.SidetoneEnabled,
            effectiveProfile.SidetoneLevelPercent,
            effectiveProfile.AutoPowerOffMinutes,
            cancellationToken).ConfigureAwait(false);

        return new ProfileApplyResult(
            DspSucceeded: dspSucceeded,
            DspError: dspError,
            SpatialResult: spatialResult,
            HardwareSucceeded: hardwareResult.Succeeded,
            HardwareError: hardwareResult.ErrorMessage);
    }

    public async Task<DspApplyResult> ApplyPlaybackDspAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode,
        string? heSuViWavPath,
        bool eqBypassed,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        EqProfile effectiveEq = eqBypassed
            ? EqProfile.CreateFlat(eqProfile.Name)
            : eqProfile;

        try
        {
            await _dspConfigWriter
                .ApplyPlaybackAsync(effectiveEq, spatialMode, heSuViWavPath, cancellationToken)
                .ConfigureAwait(false);
            return new DspApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new DspApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    public async Task<DspApplyResult> ApplyMicDspAsync(
        MicDspSettings micSettings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micSettings);

        try
        {
            await _dspConfigWriter.ApplyMicDspAsync(micSettings, cancellationToken).ConfigureAwait(false);
            return new DspApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new DspApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    public Task<SpatialSwitchResult> ApplySpatialModeAsync(
        SpatialMode mode,
        CancellationToken cancellationToken = default) =>
        _spatialAudioService.SetModeAsync(mode, cancellationToken);

    public async Task<HardwareApplyResult> ApplyHardwareStateAsync(
        IHeadsetDriver? driver,
        bool? sidetoneEnabled,
        int? sidetoneUiPercent,
        int? autoPowerOffMinutes = null,
        CancellationToken cancellationToken = default)
    {
        if (driver is null || !driver.IsConnected)
        {
            return new HardwareApplyResult(Succeeded: true);
        }

        try
        {
            HeadsetCapabilities caps = driver.Capabilities;
            bool canToggle = caps.HasFlag(HeadsetCapabilities.SidetoneToggle);
            bool canLevel = caps.HasFlag(HeadsetCapabilities.SidetoneLevel);

            if ((canToggle || canLevel) && driver is ISidetoneControl sidetone)
            {
                if (canToggle && sidetoneEnabled == true)
                {
                    await sidetone.SetSidetoneEnabledAsync(true, cancellationToken).ConfigureAwait(false);
                    if (canLevel && sidetoneUiPercent.HasValue)
                    {
                        int driverPercent = SidetoneCurveMapper.UiPercentToDriverPercent(sidetoneUiPercent.Value);
                        await sidetone.SetSidetoneLevelAsync(driverPercent, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    if (canLevel && sidetoneUiPercent.HasValue)
                    {
                        int driverPercent = SidetoneCurveMapper.UiPercentToDriverPercent(sidetoneUiPercent.Value);
                        await sidetone.SetSidetoneLevelAsync(driverPercent, cancellationToken).ConfigureAwait(false);
                    }

                    if (canToggle && sidetoneEnabled.HasValue)
                    {
                        await sidetone.SetSidetoneEnabledAsync(sidetoneEnabled.Value, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (caps.HasFlag(HeadsetCapabilities.AutoPowerOff) &&
                driver is IAutoPowerOffControl autoPowerOff &&
                autoPowerOffMinutes.HasValue)
            {
                await autoPowerOff.SetAutoPowerOffMinutesAsync(autoPowerOffMinutes.Value, cancellationToken).ConfigureAwait(false);
            }

            return new HardwareApplyResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return new HardwareApplyResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }
}
