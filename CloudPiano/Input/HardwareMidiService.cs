using System;
using System.Collections.Generic;
using NAudio.Midi;

namespace CloudPiano.Input;

public sealed record MidiDeviceItem(int DeviceIndex, string Name);

/// <summary>
/// USB / Bluetooth fiziksel MIDI klavye dinleyicisi (Velocity + Sustain/Sostenuto/Soft pedal).
/// </summary>
public sealed class HardwareMidiService : IDisposable
{
    private MidiIn? _midiIn;
    private int _connectedIndex = -1;

    public string ConnectedDeviceName { get; private set; } = "Bağlı MIDI Yok";
    public bool IsConnected => _midiIn != null;

    public event Action<int, int>? NoteOnReceived;
    public event Action<int>? NoteOffReceived;
    public event Action<bool>? SustainPedalChanged;
    public event Action<bool>? SostenutoPedalChanged;
    public event Action<bool>? SoftPedalChanged;

    public List<MidiDeviceItem> GetAvailableDevices()
    {
        var devices = new List<MidiDeviceItem>();
        try
        {
            int count = MidiIn.NumberOfDevices;
            for (int i = 0; i < count; i++)
            {
                var caps = MidiIn.DeviceInfo(i);
                devices.Add(new MidiDeviceItem(i, caps.ProductName));
            }
        }
        catch { }
        return devices;
    }

    public bool Connect(int deviceIndex, out string statusMessage)
    {
        Disconnect();

        try
        {
            if (deviceIndex < 0 || deviceIndex >= MidiIn.NumberOfDevices)
            {
                statusMessage = "MIDI cihazı seçilmedi";
                return false;
            }

            string name = MidiIn.DeviceInfo(deviceIndex).ProductName;
            _midiIn = new MidiIn(deviceIndex);
            _midiIn.MessageReceived += OnMidiMessageReceived;
            _midiIn.Start();
            _connectedIndex = deviceIndex;
            ConnectedDeviceName = name;
            statusMessage = $"Bağlandı: {name}";
            return true;
        }
        catch (Exception ex)
        {
            Disconnect();
            statusMessage = $"MIDI bağlantı hatası: {ex.Message}";
            return false;
        }
    }

    public void Disconnect()
    {
        if (_midiIn != null)
        {
            try
            {
                _midiIn.MessageReceived -= OnMidiMessageReceived;
                _midiIn.Stop();
                _midiIn.Dispose();
            }
            catch { }
            _midiIn = null;
        }
        _connectedIndex = -1;
        ConnectedDeviceName = "Bağlı MIDI Yok";
    }

    private void OnMidiMessageReceived(object? sender, MidiInMessageEventArgs e)
    {
        if (e.MidiEvent is NoteOnEvent noteOn)
        {
            if (noteOn.Velocity > 0)
                NoteOnReceived?.Invoke(noteOn.NoteNumber, noteOn.Velocity);
            else
                NoteOffReceived?.Invoke(noteOn.NoteNumber);
        }
        else if (e.MidiEvent is NoteEvent noteEv && noteEv.CommandCode == MidiCommandCode.NoteOff)
        {
            NoteOffReceived?.Invoke(noteEv.NoteNumber);
        }
        else if (e.MidiEvent is ControlChangeEvent cc)
        {
            int ctrl = (int)cc.Controller;
            bool down = cc.ControllerValue >= 64;
            if (ctrl == 64) SustainPedalChanged?.Invoke(down);
            else if (ctrl == 66) SostenutoPedalChanged?.Invoke(down);
            else if (ctrl == 67) SoftPedalChanged?.Invoke(down);
        }
    }

    public void Dispose() => Disconnect();
}
