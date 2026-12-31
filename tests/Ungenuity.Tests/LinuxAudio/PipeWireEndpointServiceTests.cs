using System.Buffers.Binary;
using System.Text;
using System.Threading.Channels;
using Ungenuity.Audio.Linux.Endpoints;
using Ungenuity.Audio.Linux.Process;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests.LinuxAudio;

public sealed class PipeWireEndpointServiceTests
{
    private const string SamplePwDumpJson = """
        [
          {
            "id": 29,
            "type": "PipeWire:Interface:Metadata",
            "props": {
              "metadata.name": "default"
            },
            "metadata": [
              { "subject": 0, "key": "default.audio.sink", "type": "Spa:String:JSON", "value": { "name": "alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo" } },
              { "subject": 0, "key": "default.audio.source", "type": "Spa:String:JSON", "value": "{\"name\":\"alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback\"}" }
            ]
          },
          {
            "id": 40,
            "type": "PipeWire:Interface:Device",
            "info": {
              "props": {
                "device.name": "alsa_card.usb-HP_HyperX_Cloud_III-00",
                "device.description": "HyperX Cloud III",
                "alsa.card_name": "HyperX Cloud III",
                "device.vendor.id": "0x03f0",
                "device.product.id": "0x089d"
              }
            }
          },
          {
            "id": 41,
            "type": "PipeWire:Interface:Device",
            "info": {
              "props": {
                "device.name": "alsa_card.usb-Kingston_HyperX_Cloud_II_Wireless-00",
                "device.description": "Kingston Headset",
                "alsa.card_name": "HyperX Cloud II Wireless",
                "device.vendor.id": 2385,
                "device.product.id": 5912
              }
            }
          },
          {
            "id": 50,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Sink",
                "node.name": "alsa_output.pci-0000_00_1f.3.analog-stereo",
                "node.description": "Built-in Audio Analog Stereo",
                "device.id": 99
              }
            }
          },
          {
            "id": 51,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Sink",
                "node.name": "alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo",
                "node.description": "Headset Output",
                "device.id": 40
              }
            }
          },
          {
            "id": 52,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Source",
                "node.name": "alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback",
                "node.description": "Headset Mic",
                "device.id": 40
              }
            }
          },
          {
            "id": 53,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Sink",
                "node.name": "alsa_output.usb-Kingston-00.analog-stereo",
                "node.description": "Kingston Output",
                "device.id": 41
              }
            }
          },
          {
            "id": 88,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Sink",
                "node.name": "ungenuity.playback.eq",
                "node.description": "Ungenuity (HyperX Cloud III)",
                "device.vendor.id": "0x03f0",
                "device.product.id": "0x089d"
              }
            }
          },
          {
            "id": 89,
            "type": "PipeWire:Interface:Node",
            "info": {
              "props": {
                "media.class": "Audio/Source",
                "node.name": "ungenuity.mic.dsp",
                "node.description": "Ungenuity Mic (HyperX Cloud III)",
                "device.vendor.id": "0x03f0",
                "device.product.id": "0x089d"
              }
            }
          }
        ]
        """;

    [Fact]
    public void Parse_ResolvesDevicesNodesDefaultMetadataHexAndDecimalUsbIds()
    {
        PipeWireGraphSnapshot snapshot = PipeWireDumpParser.Parse(SamplePwDumpJson);

        Assert.Equal(2, snapshot.Devices.Count);
        Assert.Equal("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", snapshot.DefaultSinkName);
        Assert.Equal("alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback", snapshot.DefaultSourceName);

        PipeWireNodeInfo cloud3Sink = snapshot.Nodes.Single(n => n.Id == 51);
        Assert.Equal(0x03F0, cloud3Sink.VendorId);
        Assert.Equal(0x089D, cloud3Sink.ProductId);
        Assert.Equal("HyperX Cloud III", cloud3Sink.DeviceDescription);
        Assert.True(cloud3Sink.IsDefault);

        PipeWireNodeInfo cloud3Source = snapshot.Nodes.Single(n => n.Id == 52);
        Assert.True(cloud3Source.IsDefault);

        // Decimal VID/PID (2385 = 0x0951, 5912 = 0x1718)
        PipeWireNodeInfo kingstonSink = snapshot.Nodes.Single(n => n.Id == 53);
        Assert.Equal(0x0951, kingstonSink.VendorId);
        Assert.Equal(0x1718, kingstonSink.ProductId);
        Assert.False(kingstonSink.IsDefault);
    }

    [Fact]
    public async Task EndpointDiscovery_MatchesUsbVidPidAndStrictlyExcludesUngenuityVirtualNodes()
    {
        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (_, _) => new LinuxProcessResult(0, SamplePwDumpJson, string.Empty),
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);

        IReadOnlyList<AudioEndpointInfo> playbackEndpoints = await service.GetPlaybackEndpointsAsync();
        IReadOnlyList<AudioEndpointInfo> captureEndpoints = await service.GetCaptureEndpointsAsync();

        Assert.DoesNotContain(playbackEndpoints, e => e.Id.StartsWith("ungenuity.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(captureEndpoints, e => e.Id.StartsWith("ungenuity.", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, playbackEndpoints.Count);
        Assert.Single(captureEndpoints);

        AudioEndpointInfo? cloud3Playback = await service.FindHeadsetPlaybackEndpointAsync();
        AudioEndpointInfo? cloud3Capture = await service.FindHeadsetCaptureEndpointAsync();

        Assert.NotNull(cloud3Playback);
        Assert.Equal("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", cloud3Playback.Id);
        Assert.NotNull(cloud3Capture);
        Assert.Equal("alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback", cloud3Capture.Id);

        // Switch target to Kingston (decimal VID/PID in dump)
        service.SetAudioTarget(HeadsetAudioTarget.Cloud2WirelessKingston);
        AudioEndpointInfo? kingstonPlayback = await service.FindHeadsetPlaybackEndpointAsync();
        Assert.NotNull(kingstonPlayback);
        Assert.Equal("alsa_output.usb-Kingston-00.analog-stereo", kingstonPlayback.Id);
    }

    [Fact]
    public async Task FindHeadsetPlaybackEndpointAsync_FallsBackToSubstringNameMatchWhenUsbIdsAbsent()
    {
        const string noUsbJson = """
            [
              {
                "id": 70,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "ungenuity.playback.eq",
                    "node.description": "HyperX Cloud Alpha Wireless Virtual"
                  }
                }
              },
              {
                "id": 71,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "alsa_output.usb-alpha-00.analog-stereo",
                    "alsa.card_name": "HyperX Cloud Alpha Wireless"
                  }
                }
              }
            ]
            """;

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (_, _) => new LinuxProcessResult(0, noUsbJson, string.Empty),
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.CloudAlphaWireless, enableMonitoring: false);
        AudioEndpointInfo? match = await service.FindHeadsetPlaybackEndpointAsync();

        Assert.NotNull(match);
        Assert.Equal("alsa_output.usb-alpha-00.analog-stereo", match.Id);
    }

    [Fact]
    public async Task FindHeadsetPlaybackEndpointAsync_DistinguishesHpAndKingstonCloud2WirelessByUsbVidPidAndFallsBackToName()
    {
        const string bothCloud2Json = """
            [
              {
                "id": 41,
                "type": "PipeWire:Interface:Device",
                "info": {
                  "props": {
                    "device.description": "HyperX Cloud II Wireless",
                    "alsa.card_name": "HyperX Cloud II Wireless",
                    "device.vendor.id": "0x0951",
                    "device.product.id": "0x1718"
                  }
                }
              },
              {
                "id": 42,
                "type": "PipeWire:Interface:Device",
                "info": {
                  "props": {
                    "device.description": "HyperX Cloud II Wireless",
                    "alsa.card_name": "HyperX Cloud II Wireless",
                    "device.vendor.id": "0x03f0",
                    "device.product.id": "0x018b"
                  }
                }
              },
              {
                "id": 61,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "alsa_output.usb-Kingston_HyperX_Cloud_II_Wireless-00.analog-stereo",
                    "node.description": "Kingston Cloud II Wireless",
                    "device.id": 41
                  }
                }
              },
              {
                "id": 62,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "alsa_output.usb-HP_HyperX_Cloud_II_Wireless-00.analog-stereo",
                    "node.description": "HP Cloud II Wireless",
                    "device.id": 42
                  }
                }
              },
              {
                "id": 63,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Source",
                    "node.name": "alsa_input.usb-HP_HyperX_Cloud_II_Wireless-00.mono-fallback",
                    "node.description": "HP Cloud II Wireless Mic",
                    "device.id": 42
                  }
                }
              }
            ]
            """;

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (_, _) => new LinuxProcessResult(0, bothCloud2Json, string.Empty),
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud2WirelessHp, enableMonitoring: false);
        AudioEndpointInfo? hpSink = await service.FindHeadsetPlaybackEndpointAsync();
        AudioEndpointInfo? hpSource = await service.FindHeadsetCaptureEndpointAsync();
        Assert.NotNull(hpSink);
        Assert.Equal("alsa_output.usb-HP_HyperX_Cloud_II_Wireless-00.analog-stereo", hpSink.Id);
        Assert.NotNull(hpSource);
        Assert.Equal("alsa_input.usb-HP_HyperX_Cloud_II_Wireless-00.mono-fallback", hpSource.Id);

        service.SetAudioTarget(HeadsetAudioTarget.Cloud2WirelessKingston);
        AudioEndpointInfo? kingstonSink = await service.FindHeadsetPlaybackEndpointAsync();
        Assert.NotNull(kingstonSink);
        Assert.Equal("alsa_output.usb-Kingston_HyperX_Cloud_II_Wireless-00.analog-stereo", kingstonSink.Id);

        const string noUsbHpJson = """
            [
              {
                "id": 71,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "alsa_output.usb-hp-c2w-00.analog-stereo",
                    "alsa.card_name": "HyperX Cloud II Wireless"
                  }
                }
              }
            ]
            """;

        runner.CommandHandler = (_, _) => new LinuxProcessResult(0, noUsbHpJson, string.Empty);
        service.SetAudioTarget(HeadsetAudioTarget.Cloud2WirelessHp);
        AudioEndpointInfo? fallbackSink = await service.FindHeadsetPlaybackEndpointAsync();
        Assert.NotNull(fallbackSink);
        Assert.Equal("alsa_output.usb-hp-c2w-00.analog-stereo", fallbackSink.Id);
    }

    [Fact]
    public async Task WpctlVolumeAndMute_ParsesAndExecutesCommandsAndWrapsErrorsInAudioBackendException()
    {
        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (exe, args) =>
            {
                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    return new LinuxProcessResult(0, SamplePwDumpJson, string.Empty);
                }

                if (exe.EndsWith("wpctl", StringComparison.Ordinal) && args.Count == 2 && args[0] == "get-volume")
                {
                    return args[1] == "52"
                        ? new LinuxProcessResult(0, "Volume: 0.42 [MUTED]\n", string.Empty)
                        : new LinuxProcessResult(0, "Volume: 0.85\n", string.Empty);
                }

                if (exe.EndsWith("wpctl", StringComparison.Ordinal) && args.Count == 3)
                {
                    return new LinuxProcessResult(0, string.Empty, string.Empty);
                }

                return new LinuxProcessResult(1, string.Empty, "unexpected command");
            },
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);

        float playbackVol = await service.GetMasterVolumeAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo");
        bool playbackMute = await service.GetMuteAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo");
        bool? captureMute = await service.GetCaptureMuteAsync();

        Assert.Equal(0.85f, playbackVol, precision: 3);
        Assert.False(playbackMute);
        Assert.True(captureMute);

        await service.SetMasterVolumeAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", 1.25f);
        await service.SetMuteAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", true);
        await service.SetCaptureMuteAsync(false);

        Assert.Contains(runner.ExecutedCommands, c =>
            c.FileName.EndsWith("wpctl", StringComparison.Ordinal) &&
            c.Arguments.SequenceEqual(["set-volume", "51", "1.000"]));
        Assert.Contains(runner.ExecutedCommands, c =>
            c.FileName.EndsWith("wpctl", StringComparison.Ordinal) &&
            c.Arguments.SequenceEqual(["set-mute", "51", "1"]));
        Assert.Contains(runner.ExecutedCommands, c =>
            c.FileName.EndsWith("wpctl", StringComparison.Ordinal) &&
            c.Arguments.SequenceEqual(["set-mute", "52", "0"]));

        // Failing wpctl returns AudioBackendException with exit code
        runner.CommandHandler = (exe, _) => exe.EndsWith("pw-dump", StringComparison.Ordinal)
            ? new LinuxProcessResult(0, SamplePwDumpJson, string.Empty)
            : new LinuxProcessResult(2, string.Empty, "node not found");

        AudioBackendException ex = await Assert.ThrowsAsync<AudioBackendException>(
            () => service.GetMasterVolumeAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo"));
        Assert.Equal(2, ex.ErrorCode);
        Assert.Contains("node not found", ex.Message);

        // Invalid wpctl output format throws AudioBackendException
        runner.CommandHandler = (_, _) => new LinuxProcessResult(0, "NotAVolumeLine", string.Empty);
        await Assert.ThrowsAsync<AudioBackendException>(() => service.GetMasterVolumeAsync("51"));
    }

    [Fact]
    public async Task LiveMicMetering_SpawnsPwCatOnlyWhenStarted_ReadsChunkedFloat32Peaks_AndTerminatesOnStop()
    {
        var pcmStream = new ChunkedMemoryStream();
        FakeManagedLinuxProcess? spawnedPwCat = null;

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (_, _) => new LinuxProcessResult(0, SamplePwDumpJson, string.Empty),
            ManagedProcessFactory = (exe, args) =>
            {
                spawnedPwCat = new FakeManagedLinuxProcess(exe, args, pcmStream);
                return spawnedPwCat;
            },
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);
        AudioEndpointInfo? capture = await service.FindHeadsetCaptureEndpointAsync();
        Assert.NotNull(capture);
        Assert.Empty(runner.StartedProcesses);

        service.StartMicMetering();

        Assert.NotNull(spawnedPwCat);
        Assert.EndsWith("pw-cat", spawnedPwCat.FileName, StringComparison.Ordinal);
        Assert.Equal(
            ["--record", "--target", "alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback", "--format", "f32", "--rate", "48000", "--channels", "1", "-"],
            spawnedPwCat.Arguments);

        // Split a single float32 sample (-0.75f) across two writes to verify remainder-byte handling.
        byte[] sampleBytes = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(sampleBytes.AsSpan(0, 4), 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(sampleBytes.AsSpan(4, 4), -0.75f);
        pcmStream.WriteChunk(sampleBytes[..6]);
        pcmStream.WriteChunk(sampleBytes[6..]);

        float peak = 0.0f;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            peak = service.GetHeadsetMicPeakLevel();
            if (peak >= 0.7f)
            {
                break;
            }

            await Task.Delay(25);
        }

        Assert.Equal(0.75f, peak, precision: 3);
        Assert.Equal(0.75f, service.GetPeakLevel(capture.Id), precision: 3);
        Assert.Equal(0.0f, service.GetPeakLevel("other-node"), precision: 3);

        service.StopMicMetering();
        Assert.True(spawnedPwCat.TerminateCallCount >= 1);
        Assert.True(spawnedPwCat.HasExited);
        Assert.Equal(0.0f, service.GetHeadsetMicPeakLevel());
    }

    [Fact]
    public async Task Monitor_IgnoresVirtualOnlyChanges_RaisesEventsOnHardwareAndVolumeChange_AndStopsOnDispose()
    {
        string currentDump = SamplePwDumpJson;
        float currentPlaybackVolume = 0.80f;
        bool currentPlaybackMuted = false;

        var monitorStream = new ChunkedMemoryStream();
        FakeManagedLinuxProcess? monitorProcess = null;

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (exe, args) =>
            {
                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    return new LinuxProcessResult(0, currentDump, string.Empty);
                }

                if (exe.EndsWith("wpctl", StringComparison.Ordinal) && args.Count == 2 && args[0] == "get-volume")
                {
                    string mutedSuffix = currentPlaybackMuted ? " [MUTED]" : string.Empty;
                    return new LinuxProcessResult(
                        0,
                        $"Volume: {currentPlaybackVolume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}{mutedSuffix}\n",
                        string.Empty);
                }

                return new LinuxProcessResult(0, string.Empty, string.Empty);
            },
            ManagedProcessFactory = (exe, args) =>
            {
                monitorProcess = new FakeManagedLinuxProcess(exe, args, monitorStream);
                return monitorProcess;
            },
        };

        using var service = new PipeWireEndpointService(
            runner,
            HeadsetAudioTarget.Cloud3Wired,
            enableMonitoring: true,
            monitorDebounceDelay: TimeSpan.FromMilliseconds(20));

        var endpointsChangedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var volumeChangedTcs = new TaskCompletionSource<AudioVolumeChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        int endpointsChangedCount = 0;

        service.EndpointsChanged += (_, _) =>
        {
            Interlocked.Increment(ref endpointsChangedCount);
            endpointsChangedTcs.TrySetResult();
        };
        service.EndpointVolumeChanged += (_, e) => volumeChangedTcs.TrySetResult(e);

        await service.FindHeadsetPlaybackEndpointAsync();
        await service.GetMasterVolumeAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo");

        Assert.NotNull(monitorProcess);
        Assert.Equal(["--monitor"], monitorProcess.Arguments);

        // Emit monitor frame when only a virtual node changed -> must NOT raise EndpointsChanged
        currentDump = SamplePwDumpJson.Replace("\"id\": 88", "\"id\": 98", StringComparison.Ordinal);
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes("[{\"id\":98}]\n"));
        await Task.Delay(80);
        Assert.Equal(0, Volatile.Read(ref endpointsChangedCount));

        // Emit monitor frame with volume change -> raises EndpointVolumeChanged
        currentPlaybackVolume = 0.35f;
        currentPlaybackMuted = true;
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes("[{\"id\":51}]\n"));

        AudioVolumeChangedEventArgs volArgs = await volumeChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", volArgs.EndpointId);
        Assert.False(volArgs.IsCapture);
        Assert.Equal(0.35f, volArgs.MasterVolumeScalar, precision: 2);
        Assert.True(volArgs.Muted);

        // Emit monitor frame with hardware node ID change -> raises EndpointsChanged
        currentDump = currentDump.Replace("\"id\": 53", "\"id\": 63", StringComparison.Ordinal);
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes("[{\"id\":63}]\n"));
        await endpointsChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref endpointsChangedCount) >= 1);

        monitorStream.Complete();
        service.Dispose();
        Assert.True(monitorProcess.TerminateCallCount >= 1);
        Assert.True(monitorProcess.HasExited);
    }

    [Fact]
    public async Task Monitor_IgnoresClientAndTransientFrames_DoesNotSelfTriggerSpawnLoop()
    {
        string currentDump = SamplePwDumpJson;
        float currentPlaybackVolume = 0.80f;
        int nextClientId = 500;
        var monitorStream = new ChunkedMemoryStream();
        FakeManagedLinuxProcess? monitorProcess = null;

        void EmitClientChurn()
        {
            int clientId = Interlocked.Increment(ref nextClientId);
            monitorStream.WriteChunk(Encoding.UTF8.GetBytes(
                $"[{{\"id\":{clientId},\"type\":\"PipeWire:Interface:Client\",\"info\":{{\"props\":{{\"application.name\":\"pw-dump\"}}}}}}]\n"));
            monitorStream.WriteChunk(Encoding.UTF8.GetBytes(
                $"[{{\"id\":{clientId},\"info\":null}}]\n"));
        }

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (exe, args) =>
            {
                if (monitorProcess is not null)
                {
                    EmitClientChurn();
                }

                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    return new LinuxProcessResult(0, currentDump, string.Empty);
                }

                if (exe.EndsWith("wpctl", StringComparison.Ordinal) && args.Count == 2 && args[0] == "get-volume")
                {
                    return new LinuxProcessResult(
                        0,
                        $"Volume: {currentPlaybackVolume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}\n",
                        string.Empty);
                }

                return new LinuxProcessResult(0, string.Empty, string.Empty);
            },
            ManagedProcessFactory = (exe, args) =>
            {
                monitorProcess = new FakeManagedLinuxProcess(exe, args, monitorStream);
                // Real pw-dump --monitor always emits the initial full-graph dump as its first frame
                // immediately upon connecting, before subsequent client add/remove events arrive.
                monitorStream.WriteChunk(Encoding.UTF8.GetBytes("""
                    [
                      { "id": 0, "type": "PipeWire:Interface:Core" },
                      { "id": 29, "type": "PipeWire:Interface:Metadata", "props": { "metadata.name": "default" } },
                      { "id": 40, "type": "PipeWire:Interface:Device" },
                      { "id": 51, "type": "PipeWire:Interface:Node", "info": { "props": { "media.class": "Audio/Sink", "node.name": "alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo" } } },
                      { "id": 900, "type": "PipeWire:Interface:Client" }
                    ]
                    """));
                monitorStream.WriteChunk(Encoding.UTF8.GetBytes("\n"));
                return monitorProcess;
            },
        };

        using var service = new PipeWireEndpointService(
            runner,
            HeadsetAudioTarget.Cloud3Wired,
            enableMonitoring: true,
            monitorDebounceDelay: TimeSpan.FromMilliseconds(20));

        var endpointsChangedCount = 0;
        var volumeChangedTcs = new TaskCompletionSource<AudioVolumeChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpointsChangedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        service.EndpointsChanged += (_, _) =>
        {
            Interlocked.Increment(ref endpointsChangedCount);
            endpointsChangedTcs.TrySetResult();
        };
        service.EndpointVolumeChanged += (_, e) => volumeChangedTcs.TrySetResult(e);

        await service.FindHeadsetPlaybackEndpointAsync();
        await service.GetMasterVolumeAsync("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo");

        Assert.NotNull(monitorProcess);

        int baselineCommands = runner.ExecutedCommands.Count;

        // Emit transient/unrelated frames that previously caused a ~250 ms self-triggering spawn loop.
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes(
            """[{"id":901,"type":"PipeWire:Interface:Client","info":{"props":{"application.name":"wpctl"}}}]""" + "\n" +
            """[{"id":901,"info":null}]""" + "\n" +
            """[{"id":902,"type":"PipeWire:Interface:Link"}]""" + "\n" +
            """[{"id":903,"type":"PipeWire:Interface:Port"}]""" + "\n" +
            """[{"id":904,"type":"PipeWire:Interface:Node","info":{"props":{"media.class":"Stream/Output/Audio","node.name":"app.stream"}}}]""" + "\n" +
            """[{"id":904,"info":null}]""" + "\n" +
            """[{"id":905,"type":"PipeWire:Interface:Node","info":{"props":{"media.class":"Audio/Sink","node.name":"ungenuity.playback.eq"}}}]""" + "\n" +
            """[{"id":905,"info":null}]""" + "\n" +
            """[{"id":906,"type":"PipeWire:Interface:Metadata","props":{"metadata.name":"settings"}}]""" + "\n" +
            """[{"id":51,"type":"PipeWire:Interface:Node","info":{"change-mask":["state"],"props":{"media.class":"Audio/Sink","node.name":"alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo"}}}]""" + "\n"));

        await Task.Delay(200);
        Assert.Equal(baselineCommands, runner.ExecutedCommands.Count);
        Assert.Equal(0, Volatile.Read(ref endpointsChangedCount));

        // Genuine volume/params update on a known hardware node triggers exactly one refresh
        // and must NOT loop even though the refresh itself emits Client add/remove frames.
        currentPlaybackVolume = 0.45f;
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes(
            """[{"id":51,"type":"PipeWire:Interface:Node","info":{"change-mask":["params"],"props":{"media.class":"Audio/Sink","node.name":"alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo"}}}]""" + "\n"));

        AudioVolumeChangedEventArgs volArgs = await volumeChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0.45f, volArgs.MasterVolumeScalar, precision: 2);

        await Task.Delay(200);
        int afterOneRefresh = runner.ExecutedCommands.Count;
        Assert.Equal(baselineCommands + 2, afterOneRefresh); // 1 pw-dump + 1 wpctl get-volume

        // Genuine removal of a known hardware node triggers EndpointsChanged.
        currentDump = SamplePwDumpJson.Replace("\"id\": 53", "\"id\": 63", StringComparison.Ordinal);
        monitorStream.WriteChunk(Encoding.UTF8.GetBytes("""[{"id":53,"info":null}]""" + "\n"));
        await endpointsChangedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(Volatile.Read(ref endpointsChangedCount) >= 1);

        monitorStream.Complete();
        service.Dispose();
    }

    [Fact]
    public async Task ParseAndQuery_ExtractsChannelVolumesScalarVolumeAndMuteFromPwDump_WithoutWpctlGetVolume()
    {
        const string dumpWithPropsJson = """
            [
              {
                "id": 29,
                "type": "PipeWire:Interface:Metadata",
                "props": { "metadata.name": "default" },
                "metadata": [
                  { "subject": 0, "key": "default.audio.sink", "value": { "name": "alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo" } },
                  { "subject": 0, "key": "default.audio.source", "value": { "name": "alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback" } }
                ]
              },
              {
                "id": 40,
                "type": "PipeWire:Interface:Device",
                "info": {
                  "props": {
                    "device.description": "HyperX Cloud III",
                    "device.vendor.id": "0x03f0",
                    "device.product.id": "0x089d"
                  }
                }
              },
              {
                "id": 51,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Sink",
                    "node.name": "alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo",
                    "node.description": "Headset Output",
                    "device.id": 40
                  },
                  "params": {
                    "Props": [
                      { "mute": false, "channelVolumes": [0.125, 0.125] }
                    ]
                  }
                }
              },
              {
                "id": 52,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {
                    "media.class": "Audio/Source",
                    "node.name": "alsa_input.usb-HP_HyperX_Cloud_III-00.mono-fallback",
                    "node.description": "Headset Mic",
                    "device.id": 40
                  },
                  "params": {
                    "Props": [
                      { "mute": true, "volume": 0.512 }
                    ]
                  }
                }
              }
            ]
            """;

        var runner = new FakeLinuxProcessRunner
        {
            CommandHandler = (exe, args) =>
            {
                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    return new LinuxProcessResult(0, dumpWithPropsJson, string.Empty);
                }

                return new LinuxProcessResult(1, string.Empty, $"unexpected {exe} {string.Join(' ', args)}");
            },
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);

        AudioEndpointInfo? playback = await service.FindHeadsetPlaybackEndpointAsync();
        AudioEndpointInfo? capture = await service.FindHeadsetCaptureEndpointAsync();
        Assert.NotNull(playback);
        Assert.NotNull(capture);

        float pbVol = await service.GetMasterVolumeAsync(playback.Id);
        bool pbMute = await service.GetMuteAsync(playback.Id);
        float capVol = await service.GetMasterVolumeAsync(capture.Id);
        bool? capMute = await service.GetCaptureMuteAsync();

        // cbrt(0.125) == 0.50, cbrt(0.512) == 0.80
        Assert.Equal(0.5f, pbVol, precision: 3);
        Assert.False(pbMute);
        Assert.Equal(0.8f, capVol, precision: 3);
        Assert.True(capMute);

        Assert.DoesNotContain(runner.ExecutedCommands, c =>
            c.FileName.EndsWith("wpctl", StringComparison.Ordinal) &&
            c.Arguments.Count > 0 &&
            c.Arguments[0] == "get-volume");
    }

    [Fact]
    public async Task QueryGraphAsync_SingleFlight_SharesInFlightPwDumpAcrossConcurrentCallers()
    {
        int pwDumpCount = 0;
        var gate = new TaskCompletionSource<LinuxProcessResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeLinuxProcessRunner
        {
            AsyncCommandHandler = (exe, _) =>
            {
                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref pwDumpCount);
                    return gate.Task;
                }

                return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
            },
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);

        Task<AudioEndpointInfo?> t1 = service.FindHeadsetPlaybackEndpointAsync();
        Task<AudioEndpointInfo?> t2 = service.FindHeadsetCaptureEndpointAsync();
        Task<IReadOnlyList<AudioEndpointInfo>> t3 = service.GetPlaybackEndpointsAsync();

        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref pwDumpCount));

        gate.SetResult(new LinuxProcessResult(0, SamplePwDumpJson, string.Empty));
        await Task.WhenAll(t1, t2, t3);

        Assert.NotNull(await t1);
        Assert.NotNull(await t2);
        Assert.Equal(3, (await t3).Count);
        Assert.Equal(1, Volatile.Read(ref pwDumpCount));

        // Tight sequential queries must never reuse an already-completed single-flight snapshot.
        int iteration = 0;
        runner.AsyncCommandHandler = (exe, _) =>
        {
            if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref pwDumpCount);
                string nodeName = $"alsa_output.usb-fresh-{iteration}-00.analog-stereo";
                string json = $$"""
                    [
                      {
                        "id": 40,
                        "type": "PipeWire:Interface:Device",
                        "info": {
                          "props": {
                            "device.description": "HyperX Cloud III",
                            "device.vendor.id": "0x03f0",
                            "device.product.id": "0x089d"
                          }
                        }
                      },
                      {
                        "id": 51,
                        "type": "PipeWire:Interface:Node",
                        "info": {
                          "props": {
                            "media.class": "Audio/Sink",
                            "node.name": "{{nodeName}}",
                            "node.description": "Headset Output",
                            "device.id": 40
                          }
                        }
                      }
                    ]
                    """;
                return Task.FromResult(new LinuxProcessResult(0, json, string.Empty));
            }

            return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
        };

        for (int i = 0; i < 50; i++)
        {
            iteration = i;
            AudioEndpointInfo? endpoint = await service.FindHeadsetPlaybackEndpointAsync();
            Assert.NotNull(endpoint);
            Assert.Equal($"alsa_output.usb-fresh-{i}-00.analog-stereo", endpoint.Id);
            Assert.Equal(1 + (i + 1), Volatile.Read(ref pwDumpCount));
        }

        // Immediate retry after a failed pw-dump must execute a fresh query instead of replaying the failure.
        int countBeforeFailure = Volatile.Read(ref pwDumpCount);
        runner.AsyncCommandHandler = (exe, _) =>
        {
            if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref pwDumpCount);
                return Task.FromResult(new LinuxProcessResult(1, string.Empty, "transient pw-dump error"));
            }

            return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
        };

        await Assert.ThrowsAsync<AudioBackendException>(() => service.FindHeadsetPlaybackEndpointAsync());

        runner.AsyncCommandHandler = (exe, _) =>
        {
            if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref pwDumpCount);
                return Task.FromResult(new LinuxProcessResult(0, SamplePwDumpJson, string.Empty));
            }

            return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
        };

        AudioEndpointInfo? recovered = await service.FindHeadsetPlaybackEndpointAsync();
        Assert.NotNull(recovered);
        Assert.Equal("alsa_output.usb-HP_HyperX_Cloud_III-00.analog-stereo", recovered.Id);
        Assert.Equal(countBeforeFailure + 2, Volatile.Read(ref pwDumpCount));
    }

    [Fact]
    public async Task SetCaptureMuteAsync_CoalescesRapidTogglesToLatestWins_AndSkipsRedundantPwDump()
    {
        int wpctlMuteCalls = 0;
        int pwDumpCalls = 0;
        var firstWpctlEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstWpctl = new TaskCompletionSource<LinuxProcessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentMuteValues = new List<string>();

        var runner = new FakeLinuxProcessRunner
        {
            AsyncCommandHandler = (exe, args) =>
            {
                if (exe.EndsWith("pw-dump", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref pwDumpCalls);
                    return Task.FromResult(new LinuxProcessResult(0, SamplePwDumpJson, string.Empty));
                }

                if (exe.EndsWith("wpctl", StringComparison.Ordinal) && args.Count == 3 && args[0] == "set-mute")
                {
                    int callNum = Interlocked.Increment(ref wpctlMuteCalls);
                    lock (sentMuteValues)
                    {
                        sentMuteValues.Add(args[2]);
                    }

                    if (callNum == 1)
                    {
                        firstWpctlEntered.TrySetResult();
                        return releaseFirstWpctl.Task;
                    }

                    return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
                }

                return Task.FromResult(new LinuxProcessResult(0, string.Empty, string.Empty));
            },
        };

        using var service = new PipeWireEndpointService(runner, HeadsetAudioTarget.Cloud3Wired, enableMonitoring: false);
        Assert.NotNull(await service.FindHeadsetCaptureEndpointAsync());
        int pwDumpAfterResolve = Volatile.Read(ref pwDumpCalls);

        // Fire 5 rapid mute toggles while the first wpctl set-mute is in flight.
        Task m1 = service.SetCaptureMuteAsync(true);
        await firstWpctlEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Task m2 = service.SetCaptureMuteAsync(false);
        Task m3 = service.SetCaptureMuteAsync(true);
        Task m4 = service.SetCaptureMuteAsync(false);
        Task m5 = service.SetCaptureMuteAsync(false);

        releaseFirstWpctl.SetResult(new LinuxProcessResult(0, string.Empty, string.Empty));
        await Task.WhenAll(m1, m2, m3, m4, m5);

        Assert.Equal(pwDumpAfterResolve, Volatile.Read(ref pwDumpCalls));
        Assert.Equal(2, Volatile.Read(ref wpctlMuteCalls));
        Assert.Equal(["1", "0"], sentMuteValues);
    }

    private sealed class ChunkedMemoryStream : Stream
    {
        private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;

        public void WriteChunk(byte[] bytes) => _channel.Writer.TryWrite(bytes);

        public void Complete() => _channel.Writer.TryComplete();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current is null || _offset >= _current.Length)
            {
                if (!await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return 0;
                }

                if (_channel.Reader.TryRead(out byte[]? next))
                {
                    _current = next;
                    _offset = 0;
                }
            }

            int toCopy = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, toCopy).CopyTo(buffer);
            _offset += toCopy;
            return toCopy;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(0x03CC, true)]
    [InlineData(0x0ACE, true)]
    [InlineData(0x0FCC, false)]
    public void PipeWireHeadsetMatcher_MatchesNew2026Cloud3WiredAndWirelessPids(int productId, bool isWired)
    {
        var nodes = new[]
        {
            new PipeWireNodeInfo(
                Id: 100,
                Name: "alsa_output.usb-HP_HyperX_Test-00.analog-stereo",
                MediaClass: "Audio/Sink",
                Description: "USB Audio Analog Stereo",
                DeviceDescription: "HyperX Audio",
                AlsaCardName: null,
                DeviceId: 10,
                VendorId: 0x03F0,
                ProductId: productId,
                IsDefault: true),
        };

        HeadsetAudioTarget target = isWired ? HeadsetAudioTarget.Cloud3Wired : HeadsetAudioTarget.Cloud3Wireless;
        PipeWireNodeInfo? matched = PipeWireHeadsetMatcher.FindBestMatch(nodes, target, isCapture: false);

        Assert.NotNull(matched);
        Assert.Equal(100, matched.Id);
    }
}
