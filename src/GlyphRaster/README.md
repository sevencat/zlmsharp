# GlyphRaster

纯托管 TrueType 文本渲染：自己解析字体表、自己算排版、自己把字形铺到像素缓冲上。

- 不依赖 GDI+ / `System.Drawing` / FreeType / SkiaSharp / WPF，也不加载任何原生库；
- 内置文泉驿微米黑（gzip 后 2.0 MB，编进 DLL），调用方**不需要目标机器安装字体**；
- 两条出口：**字形位图**（A8 覆盖率、自带抗锯齿）和**矢量轮廓**（自己用 OpenCV / SVG / GPU 画）；
- `net8.0`，无第三方依赖，裁剪 / NativeAOT 分析器 0 警告。

> **这套做法是照搬 OpenCV 5 的 UniFont（`WITH_UNIFONT`）的**：把中文字体压进二进制、运行时解压再渲染，
> 从此不依赖目标机器装了什么字体。区别只在载体——OpenCV 那套要把整套原生运行时一起带上（几十到上百 MB，
> 外加原生 DLL 部署与 AOT 的麻烦），这里只有一个 2 MB、零依赖的纯托管 DLL。

| 项 | 地址 |
| --- | --- |
| 源码 | <https://github.com/sevencat/zlmsharp/tree/main/src/GlyphRaster> |
| NuGet | `Sevencat.GlyphRaster` |
| 参考用法 | `src/ZlmSharp.Extra/Overlay/FrameOverlay.cs`（在 RGB24 监控帧上叠中文标签） |

## 为什么需要它

典型场景是**在裸像素缓冲上写中文**：OpenCV 的 `Mat`、摄像头/视频帧、服务端生成的监控截图、上位机画面。
此时常见选项各有代价：

| 方案 | 问题 |
| --- | --- |
| `System.Drawing.Common` | .NET 6+ 仅 Windows 支持，AOT 不友好 |
| `Cv2.PutText` | Hershey 矢量字体，**没有中文字形** |
| OpenCV 5 UniFont（`WITH_UNIFONT`） | 思路是正解（本项目就是照搬它），但要拖进整套 OpenCV 原生运行时 |
| SkiaSharp / SixLabors.Fonts | 功能强，但原生依赖或依赖树较大 |
| 自带点阵字库（hzk16 之类） | 只有 GB2312、无抗锯齿、字型差，还得随包分发 `.bin` |

GlyphRaster 只做一件事：把 TTF 里的二次贝塞尔轮廓扫成 A8 覆盖率位图，再按覆盖率混合到目标缓冲。
读的是 sfnt 的 9 张表，写的是调用方自己的内存，中间没有第三方组件。

## 安装

```bash
dotnet add package Sevencat.GlyphRaster --version 0.1.5
```

```xml
<PackageReference Include="Sevencat.GlyphRaster" Version="0.1.5" />
```

也可以直接把 `src/GlyphRaster` 作为 `ProjectReference`，或用 `<Reference>` 引 `GlyphRaster.dll`。

## 快速开始

### 1. 取字体

```csharp
using GlyphRaster;

// 内置字体：全局共享实例，首次访问时解压 + 解析，之后复用
var font = TextFont.BuiltIn;

// 也可以加载自己的 TTF（不支持 CFF/OTF，TTC 取第一个字体）
var myFont = TextFont.LoadFromFile("C:/Windows/Fonts/simhei.ttf");
// TextFont.Load(byte[]) / TextFont.LoadFromStream(Stream) 同理
```

> `TextFont.LoadBuiltIn()` 每次调用都会重新解析字体表、并拿到**新的字形缓存**，只能用来做一次性实例；
> 逐帧渲染请一律用 `TextFont.BuiltIn`。

### 2. 路线 A：直接画到像素缓冲（推荐）

```csharp
byte[] pixels = new byte[width * height * 3];   // RGB24，行优先
var layout = font.Layout("中文标签 0.98", 16f); // 16 = em 高度（像素）

TextPainter.DrawRgb24(
    pixels, width, height, stride: width * 3,
    layout, x: 8, y: 8, RgbColor.White);
```

画到 OpenCV 的 `CV_8UC3`（BGR24）上：

```csharp
using OpenCvSharp;
using GlyphRaster;

static void DrawLabel(Mat bgr24, string text, int x, int y, float size = 16f)
{
    if (bgr24.Type() != MatType.CV_8UC3)
    {
        throw new ArgumentException("需要 CV_8UC3 的 Mat。");
    }

    var font = TextFont.BuiltIn;                    // 不要每帧 LoadBuiltIn()
    var layout = font.Layout(text, size);
    var stride = (int)bgr24.Step();                 // 行间可能有对齐填充

    unsafe
    {
        var span = new Span<byte>((void*)bgr24.Data, stride * bgr24.Height);
        // 缓冲是 BGR 顺序，彩色文字要按 B,G,R 传入
        TextPainter.DrawRgb24(span, bgr24.Width, bgr24.Height, stride, layout, x, y, RgbColor.White);
    }
}
```

BGRA32（如 Skia / Direct2D 位图、`WritableBitmap`）用 `TextPainter.DrawBgra32`，参数一致。

### 3. 路线 B：只取轮廓，自己填充

适合描边、动画、几何运算、导出 SVG，或交给 `Cv2.FillPoly` / GPU 三角化。

```csharp
// 整段文字：按与 Layout 相同的规则推进笔位、折行
PathCollection paths = font.GetTextPaths("回口A0", 16f).Flatten(0.25f);

// 单字
GlyphPath glyph = font.GetGlyphPath('回', 16f);      // 段序列 + 包围盒
PathCollection contours = font.GetGlyphPaths('回', 16f); // 按轮廓切分

// 变换（System.Numerics.Matrix3x2）
var moved = paths.Transform(Matrix3x2.CreateTranslation(10, 20));

// 导出 SVG path data，便于肉眼调试
string d = paths.ToSvgPathData();
```

填充时要注意：

- 段终点**永远取 `X2, Y2`**；`QuadraticTo` 的 `X1, Y1` 是控制点，`LineTo` 的 `X1, Y1` 恒为 0；
- `paths.Bounds` 是墨迹包围盒，`Bounds.X/Y` 通常**不是 0**，平移要减掉，否则文字跑偏；
- 字形有孔（「回」「口」），`Cv2.FillPoly` 不看绕向一律填实，需要按有向面积（鞋带公式）区分外轮廓与孔洞，再用背景色回填；
  底色不是纯色时，直接用路线 A 更省事。

### 4. 排版与测量

```csharp
var wrapped = font.Layout("超过 MaxWidth 就自动折行的一段文字", 16f,
    new TextLayoutOptions { MaxWidth = 200f, LineHeight = 20f });

Console.WriteLine($"{wrapped.LineCount} 行, {wrapped.Width}x{wrapped.Height}");
foreach (var g in wrapped.Glyphs)      // PositionedGlyph(Mask, X, Y)
{
    if (g.Mask.IsEmpty) continue;      // 空格等无墨迹字形不在这里
}

float width = font.Measure("单行宽度", 16f);
float ascent = font.GetAscent(16f);
float lineHeight = font.GetLineHeight(16f);
```

`\n` 强制换行，`\t` 按 4 个空格推进；`MaxWidth = 0` 表示只在 `\n` 处断行。

## API 速查

| 类型 | 主要成员 | 说明 |
| --- | --- | --- |
| `TextFont` | `BuiltIn`、`Load*`、`Layout`、`Measure`、`GetGlyphMask`、`GetGlyphPath(s)`、`GetTextPaths`、`GetAdvance`、`GetAscent/GetDescent/GetLineHeight`、`HasGlyph`、`FamilyName`、`UnitsPerEm` | 门面；不实现 `IDisposable` |
| `TextLayoutOptions` | `MaxWidth`、`LineHeight` | `readonly record struct`，可 `new TextLayoutOptions { ... }` |
| `TextLayout` | `Glyphs`、`Width`、`Height`、`Ascent`、`LineHeight`、`LineCount` | 排版结果，可直接交给 `TextPainter` |
| `PositionedGlyph` | `Mask`、`X`、`Y` | 位图左上角相对排版原点 |
| `GlyphMask` | `Width`、`Height`、`OffsetX`、`OffsetY`、`Coverage`、`Advance`、`IsEmpty` | A8 覆盖率位图 |
| `TextPainter` | `DrawRgb24`、`DrawBgra32` | 只混合目标像素，越界自动裁剪 |
| `GlyphPath` | `Segments`、`MinX/MinY/MaxX/MaxY`、`Width/Height`、`ToPathCollection()` | 单字轮廓 |
| `PathCollection` | `Count`、`Bounds`、`Transform`、`Flatten`、`AsClosedPath`、`ToSvgPathData` | 多轮廓集合，`IReadOnlyList<VectorPath>` |
| `VectorPath` | `Start`、`Segments`、`IsClosed`、`Bounds`、`Transform`、`Flatten`、`AsClosed` | 一条闭合轮廓 |
| `PathSegment` | `Verb`、`X1/Y1`、`X2/Y2` | `MoveTo / LineTo / QuadraticTo / Close` |
| `EmbeddedFonts` | `Count`、`GetFontData`、`GetFontSize`、`CreateFont` | 内置字体原始字节（共享缓存） |
| `RgbColor` | `R`、`G`、`B`、`White`、`Black` | 8 位/通道 |

## 坐标与颜色约定

- `size` 是 **em 高度**（像素），不是墨迹高度；`GetAscent` 等度量也按它缩放。
- 位图路线：`TextLayout` 的原点在**首行基线左端**，`(x, y)` 传入的是这个原点的位置，
  也就是**文本块左上角**（`y` 不是基线坐标）；`layout.Height` 已含行高，可直接当文本盒用。
- `GlyphMask.OffsetY` 是位图顶边相对**基线**的偏移，向下为正，拉丁/汉字通常为负。
- 所有坐标 **y 轴向下**，与屏幕/位图一致。
- `DrawRgb24` 按 `R, G, B` 顺序写内存。缓冲是 BGR24（OpenCV）时，白色/灰色无影响，彩色要交换 R/B。
- `stride` 一律用 `Mat.Step()` 之类真实行宽，不要用 `width * 3` 硬算。

## 内置字体与许可

| 项 | 内容 |
| --- | --- |
| 字体 | 文泉驿微米黑（WenQuanYi Micro Hei） |
| 体积 | TTF 4.35 MB，gzip 后 2.01 MB，作为嵌入资源随 DLL 分发 |
| 覆盖 | GB2312/GBK 常用汉字、假名、拉丁与常用符号 |
| 来源 | 与 OpenCV 5 `WITH_UNIFONT` 下载的是同一个文件，未做任何修改 |
| 许可 | Apache License 2.0 / GPL v3 双许可（含字体嵌入例外） |

### 与 OpenCV 5 UniFont 的关系

**照搬的部分**：把字体压进二进制、运行时解压、用自己的光栅化器出字——OpenCV 5 用 `WITH_UNIFONT`
把文泉驿微米黑编进库、用 `ocv_blob2hdr` + inflate 在运行时取出来，GlyphRaster 用
`EmbeddedResource` + `GZipStream` 做同一件事，连字体文件都是同一份
（MD5 `fb79cf5b4f4c89414f1233f14c2eb273`，未做任何修改）。

**没照搬的部分**：OpenCV 的依赖。用 OpenCV 5 在画面上写中文，得引 `OpenCvSharp4` 加对应平台的
原生运行时包（几十到上百 MB，还要处理原生 DLL 部署、`runtimes/` 目录和 AOT 兼容），
而这里只有一个 2 MB 的托管 DLL：无原生库、无第三方依赖、裁剪与 NativeAOT 都能直接过。

字体许可见 `Fonts/LICENSE-WenQuanYiMicroHei.txt`；仓库整体许可为 GPL-3.0（见根目录 `LICENSE`）。

## 性能

作者本机实测：1280×720 `CV_8UC3`、50 个 OCR 标签、字号 16、预热 5 帧后取 50 帧平均，两个进程各一轮。

| 绘制方式 | 每帧耗时 |
| --- | --- |
| `Cv2.PutText` + 缓存 `FontFace` | 1.76 / 2.49 ms |
| `TextPainter.DrawRgb24`（字形位图） | 2.58 / 2.99 ms |
| `GetTextPaths` + `Cv2.FillPoly`（字形轨迹） | 13.4 / 16.8 ms |

拆解（每帧 50 个标签）：

| 环节 | 开销 |
| --- | --- |
| 框 + 标签底（`Cv2.Rectangle`） | 1.41 ms（两条路线都要付） |
| `Layout` × 50 | 0.05 ms |
| `DrawRgb24` × 50 | 约 1.2 ms |
| `GetTextPaths` × 50 | 5.44 ms |
| `+ Flatten` | 7.73 ms |

结论：只要文字 → 位图路线；需要轮廓 → 轨迹路线，并自己缓存「文本 → 轮廓」（`GetTextPaths` 是主要成本）。
无论哪条路线，都**不要每帧重建字体实例**：解析一次 `simhei.ttf` 就要 8~10 ms，重建等于丢掉全部字形缓存。

## 限制

- 只支持 `glyf` 轮廓（TrueType）；CFF/OTF（`OTTO`）不支持，请先转成 TTF。TTC 取第一个字体。
- 不做整形：没有 kerning、连字、复杂脚本（阿拉伯/印度语系）重排，逐码点推进。中日韩 + 拉丁足够。
- 折行按像素宽度逐字符判断，不按单词边界。
- 不合成粗体/斜体；需要请换字体或在调用方做变换。
- 字形缓存以 `(码点, 字号)` 为键，上限 4096 条，超出后整体清空（不是 LRU）；字号种类多的场景请自己复用少数几档字号。

## 开发

```bash
dotnet build src/GlyphRaster/GlyphRaster.csproj
dotnet test tests/ZlmSharp.Tests/ZlmSharp.Tests.csproj --filter GlyphRaster
```

`GlyphRasterTests` 覆盖：抗锯齿覆盖率、字形缓存、折行与多行、越界裁剪、位图与矢量包围盒一致性、
复合字形（「回」的内外轮廓）、`Transform`/`Flatten`/SVG 导出、内置字体加载与 CJK 覆盖、多线程共享。
