using Index.Client;
using XTools.Contracts;

namespace Index.Services;

internal sealed class FileTypeIcons
{
    private readonly Dictionary<string, IconSpec> _byExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly IconSpec _folder;
    private readonly IconSpec _file;

    public FileTypeIcons(string pluginDirectory)
    {
        _folder = Load("folder");
        _file = Load("file");
        Add("word", "doc docx docm dot dotx odt rtf wps");
        Add("sheet", "xls xlsx xlsm xlsb xlt xltx ods et csv tsv");
        Add("slides", "ppt pptx pptm pps ppsx odp dps");
        Add("pdf", "pdf");
        Add("text", "txt log nfo srt ass vtt lrc");
        Add("markdown", "md markdown mdx");
        Add("book", "epub mobi azw azw3 fb2 chm");
        Add("image", "png jpg jpeg jpe jfif gif bmp webp avif heic heif tiff tif ico raw cr2 nef dng jxl");
        Add("design", "svg svgz ai eps psd psb fig sketch xd cdr afdesign");
        Add("video", "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp m2ts rmvb");
        Add("audio", "mp3 wav flac aac m4a ogg opus wma ape aiff mid midi m3u m3u8");
        Add("archive", "zip rar 7z tar gz bz2 xz tgz zst cab lz lzma tbz2");
        Add("app", "exe com scr appimage");
        Add("installer", "msi msix msixbundle appx appxbundle apk deb rpm pkg");
        Add("shortcut", "lnk url webloc");
        Add("code", "cs csx cpp c cc cxx h hpp java kt kts py pyw js jsx mjs cjs ts tsx vue svelte go rs rb php lua swift dart scala r pl fs vb asm zig");
        Add("web", "html htm xhtml css scss sass less");
        Add("script", "bat cmd ps1 psm1 sh bash zsh vbs ahk");
        Add("data", "json jsonc jsonl xml xaml axaml yaml yml toml");
        Add("config", "ini cfg conf config env properties reg gitignore editorconfig");
        Add("database", "sql db db3 sqlite sqlite3 mdb accdb mdf");
        Add("font", "ttf otf woff woff2 ttc eot");
        Add("disk", "iso img vhd vhdx vmdk dmg");
        Add("library", "dll sys lib so dylib ocx jar nupkg");
        Add("project", "sln slnx csproj fsproj vbproj vcxproj xcodeproj gradle");

        IconSpec Load(string name) =>
            IconSpec.FromFile(Path.Combine(pluginDirectory, "icons", "types", name + ".svg"));

        void Add(string name, string extensions)
        {
            var icon = Load(name);
            foreach (var extension in extensions.Split(' '))
            {
                _byExtension.Add("." + extension, icon);
            }
        }
    }

    public IconSpec Get(IndexHit hit) => hit.IsDirectory
        ? _folder
        : _byExtension.GetValueOrDefault(Path.GetExtension(hit.Name), _file);
}
