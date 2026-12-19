using System.IO;
using System.Text;
using System.Windows;

namespace SteamMhConfigTool;

public partial class EffectsEditor
{
    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "添加已有的效果文件",
            Filter = "效果文件 (*.css, *.js)|*.css;*.js|CSS 样式 (*.css)|*.css|JavaScript 脚本 (*.js)|*.js",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dialog.FileNames);
    }

    public void AddFiles(string[] paths)
    {
        if (paths is not { Length: > 0 })
        {
            Status.Text = "请选择或拖入 CSS、JS 文件。";
            return;
        }

        int added = 0, renamed = 0;
        var skipped = new List<string>();
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        foreach (string source in paths)
        {
            string? name = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(name))
            {
                skipped.Add("请指定文件，不能使用空路径或目录");
                continue;
            }
            string ext = Path.GetExtension(name);
            string stem = Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrWhiteSpace(stem) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                ext.ToLowerInvariant() is not (".css" or ".js"))
            {
                skipped.Add($"「{name}」不是有效的 CSS 或 JS 文件");
                continue;
            }
            if (!File.Exists(source))
            {
                skipped.Add($"「{name}」不存在或不可访问");
                continue;
            }

            string text;
            try
            {
                text = File.ReadAllText(source, utf8);
                if (text.Contains('\0'))
                {
                    skipped.Add($"「{name}」含有二进制数据");
                    continue;
                }
            }
            catch (DecoderFallbackException)
            {
                skipped.Add($"「{name}」无法解码，请转为 UTF-8 后重试");
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                skipped.Add($"「{name}」读取失败，请检查权限和文件占用");
                continue;
            }

            // Also account for files created on disk after the editor was opened.
            string path = UniqueName(stem, ext);
            if (Path.GetFileName(path).Length > 255)
            {
                skipped.Add($"「{name}」重命名后过长，请缩短文件名");
                continue;
            }
            if (added == 0)
            {
                NewFileBar.Visibility = Visibility.Collapsed;
                ShowCode();
            }
            AddDocument(path, text, true);
            added++;
            if (path != "effects/" + name) renamed++;
        }

        string summary = $"已添加 {added} 个效果文件";
        if (renamed > 0) summary += $"，其中 {renamed} 个同名文件已自动改名";
        if (skipped.Count > 0) summary += $"。跳过 {skipped.Count} 个文件。{string.Join("。", skipped)}";
        Status.Text = summary + "。";
    }
}
