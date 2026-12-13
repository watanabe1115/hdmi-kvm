namespace Ch9329Kvm.Input;

/// <summary>
/// 手元キーボードの物理キー（スキャンコード）→ USB HID usage ID。
/// 物理位置で送るので、手元と相手の配列（JIS / US）が同じなら記号もそのまま一致する。
/// </summary>
public static class KeyMap
{
    // Windows の仮想キーコード（修飾キー判定と、スキャンコードが紛らわしいキー用）
    const int VK_PAUSE = 0x13, VK_SNAPSHOT = 0x2C, VK_NUMLOCK = 0x90;
    const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
    const int VK_LMENU = 0xA4, VK_RMENU = 0xA5, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    /// <summary>修飾キーなら HID の修飾ビットを返す（左右を区別）。修飾キーでなければ 0。</summary>
    public static byte ModifierBit(int vk) => vk switch
    {
        VK_LCONTROL => 0x01, VK_LSHIFT => 0x02, VK_LMENU => 0x04, VK_LWIN => 0x08,
        VK_RCONTROL => 0x10, VK_RSHIFT => 0x20, VK_RMENU => 0x40, VK_RWIN => 0x80,
        _ => 0,
    };

    /// <summary>押したら即離す扱いにするキー（IME 系のキーは離した通知が来ないことがある）。</summary>
    public static bool IsTapOnly(byte usage) => usage is HankakuZenkaku or KatakanaHiragana;

    public const byte HankakuZenkaku = 0x35, KatakanaHiragana = 0x88, Delete = 0x4C;

    public static byte ToUsage(int vk, int scanCode, bool extended)
    {
        switch (vk)
        {
            case VK_PAUSE: return 0x48;
            case VK_NUMLOCK: return 0x53;
            case VK_SNAPSHOT: return 0x46;
        }
        var table = extended ? Extended : Normal;
        return scanCode is >= 0 and < 0x80 ? table[scanCode] : (byte)0;
    }

    static readonly byte[] Normal = BuildNormal();
    static readonly byte[] Extended = BuildExtended();

    static byte[] BuildNormal()
    {
        var t = new byte[0x80];
        t[0x01] = 0x29; // Esc
        for (int i = 0; i < 10; i++) t[0x02 + i] = (byte)(0x1E + i); // 1〜0
        t[0x0C] = 0x2D; // - =
        t[0x0D] = 0x2E; // = +   (JIS: ^ ~)
        t[0x0E] = 0x2A; // BackSpace
        t[0x0F] = 0x2B; // Tab
        Row(t, 0x10, "qwertyuiop");
        t[0x1A] = 0x2F; // [ {   (JIS: @ `)
        t[0x1B] = 0x30; // ] }   (JIS: [ {)
        t[0x1C] = 0x28; // Enter
        Row(t, 0x1E, "asdfghjkl");
        t[0x27] = 0x33; // ; :   (JIS: ; +)
        t[0x28] = 0x34; // ' "   (JIS: : *)
        t[0x29] = HankakuZenkaku; // ` ~ (JIS: 半角/全角)
        t[0x2B] = 0x31; // \ |   (JIS: ] })
        Row(t, 0x2C, "zxcvbnm");
        t[0x33] = 0x36; t[0x34] = 0x37; t[0x35] = 0x38; // , . /
        t[0x37] = 0x55; // テンキー *
        t[0x39] = 0x2C; // Space
        t[0x3A] = 0x39; // CapsLock（JIS: 英数）
        for (int i = 0; i < 10; i++) t[0x3B + i] = (byte)(0x3A + i); // F1〜F10
        t[0x46] = 0x47; // ScrollLock
        // テンキー（NumLock の状態は相手側に任せる）
        t[0x47] = 0x5F; t[0x48] = 0x60; t[0x49] = 0x61; t[0x4A] = 0x56;
        t[0x4B] = 0x5C; t[0x4C] = 0x5D; t[0x4D] = 0x5E; t[0x4E] = 0x57;
        t[0x4F] = 0x59; t[0x50] = 0x5A; t[0x51] = 0x5B; t[0x52] = 0x62; t[0x53] = 0x63;
        t[0x56] = 0x64; // ISO の \
        t[0x57] = 0x44; t[0x58] = 0x45; // F11 F12
        t[0x70] = KatakanaHiragana;
        t[0x73] = 0x87; // \ _ （ろ）
        t[0x79] = 0x8A; // 変換
        t[0x7B] = 0x8B; // 無変換
        t[0x7D] = 0x89; // ¥ |
        return t;
    }

    static byte[] BuildExtended()
    {
        var t = new byte[0x80];
        t[0x1C] = 0x58; // テンキー Enter
        t[0x35] = 0x54; // テンキー /
        t[0x47] = 0x4A; // Home
        t[0x48] = 0x52; // ↑
        t[0x49] = 0x4B; // PageUp
        t[0x4B] = 0x50; // ←
        t[0x4D] = 0x4F; // →
        t[0x4F] = 0x4D; // End
        t[0x50] = 0x51; // ↓
        t[0x51] = 0x4E; // PageDown
        t[0x52] = 0x49; // Insert
        t[0x53] = Delete;
        t[0x5D] = 0x65; // アプリケーションキー
        return t;
    }

    static void Row(byte[] t, int start, string letters)
    {
        for (int i = 0; i < letters.Length; i++) t[start + i] = (byte)(0x04 + letters[i] - 'a');
    }
}
