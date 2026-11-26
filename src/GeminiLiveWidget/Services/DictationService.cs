using System.Runtime.InteropServices;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Types text into the currently focused Windows application using Win32 SendInput (Unicode).
/// </summary>
public static class DictationService
{
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfUnicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInput Ki;
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public HardwareInput Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    public static void TypeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var inputs = new List<Input>(text.Length * 2);
        foreach (var ch in text)
        {
            if (ch == '\r')
            {
                continue;
            }

            if (ch == '\n')
            {
                inputs.Add(CreateVirtualKey(0x0D, keyUp: false));
                inputs.Add(CreateVirtualKey(0x0D, keyUp: true));
                continue;
            }

            inputs.Add(new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Ki = new KeyboardInput
                    {
                        WVk = 0,
                        WScan = ch,
                        DwFlags = KeyeventfUnicode
                    }
                }
            });
            inputs.Add(new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Ki = new KeyboardInput
                    {
                        WVk = 0,
                        WScan = ch,
                        DwFlags = KeyeventfUnicode | KeyeventfKeyup
                    }
                }
            });
        }

        if (inputs.Count > 0)
        {
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
        }
    }

    public static void SendCtrlC()
    {
        const ushort vkControl = 0x11;
        const ushort vkC = 0x43;
        var inputs = new[]
        {
            CreateVirtualKey(vkControl, keyUp: false),
            CreateVirtualKey(vkC, keyUp: false),
            CreateVirtualKey(vkC, keyUp: true),
            CreateVirtualKey(vkControl, keyUp: true)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private static Input CreateVirtualKey(ushort vk, bool keyUp)
    {
        return new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Ki = new KeyboardInput
                {
                    WVk = vk,
                    WScan = 0,
                    DwFlags = keyUp ? KeyeventfKeyup : 0
                }
            }
        };
    }
}
