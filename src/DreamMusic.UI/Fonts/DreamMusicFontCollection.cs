using System;
using Avalonia.Media.Fonts;

namespace DreamMusic.Fonts;

/// <summary>
/// 注册 Assets/Fonts 目录下全部内嵌 OFL 字体到自定义集合 fonts:DreamMusicFonts。
/// 引用方式：fonts:DreamMusicFonts#内部族名（用字体 nameID1 英文完整名，保证必然命中）。
/// 相比“具体文件 URI + #族名”的写法，目录枚举不会踩到文件名通配匹配的坑。
/// </summary>
public sealed class DreamMusicFontCollection : EmbeddedFontCollection
{
    public DreamMusicFontCollection()
        : base(
            new Uri("fonts:DreamMusicFonts", UriKind.Absolute),
            new Uri("avares://DreamMusic.UI/Assets/Fonts", UriKind.Absolute))
    {
    }
}
