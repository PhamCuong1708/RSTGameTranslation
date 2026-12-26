using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Context;

public sealed record GenrePresetDefinition(
    string Id,
    string DisplayName,
    string DefaultTone,
    string DefaultSelfPronoun,
    string DefaultAddressPronoun,
    string HonorificRules,
    string Description);

/// <summary>
/// Built-in editable genre presets for Vietnamese pronoun & honorific consistency.
/// Users can apply a preset to any StoryProfile and customize every field freely.
/// </summary>
public static class GenrePresets
{
    public const string School = "school";
    public const string ModernPolite = "modern_polite";
    public const string Wuxia = "wuxia";

    private static readonly Dictionary<string, GenrePresetDefinition> Presets =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [School] = new(
                Id: School,
                DisplayName: "Học đường (tớ / cậu)",
                DefaultTone: "Trẻ trung, tự nhiên, gần gũi kiểu học sinh; bạn cùng lứa xưng 'tớ' gọi 'cậu'.",
                DefaultSelfPronoun: "tớ",
                DefaultAddressPronoun: "cậu",
                HonorificRules: "-san: bỏ hoặc dịch anh/chị/bạn tùy vai; -chan/-kun: giữ tên thân mật hoặc gọi cậu; -senpai: tiền bối hoặc anh/chị khóa trên; -sensei: thầy/cô.",
                Description: "Phù hợp manga/visual novel học đường; bạn bè dùng tớ/cậu, đàn anh/chị dùng tiền bối/anh/chị."),

            [ModernPolite] = new(
                Id: ModernPolite,
                DisplayName: "Hiện đại lịch sự (tôi / anh / chị)",
                DefaultTone: "Lịch sự, hiện đại, chuẩn mực; mặc định xưng 'tôi' và gọi 'anh/chị' hoặc 'bạn' theo tuổi tác.",
                DefaultSelfPronoun: "tôi",
                DefaultAddressPronoun: "anh/chị",
                HonorificRules: "-san: anh/chị/ông/bà (nhất quán theo giới tính và tuổi); -sama: ngài/quý ngài; -senpai: anh/chị tiền bối; -chan: chỉ dùng tên khi thân thiết.",
                Description: "Phù hợp truyện đời thường, trinh thám, công sở, hội thoại hiện đại."),

            [Wuxia] = new(
                Id: Wuxia,
                DisplayName: "Kiếm hiệp / Cổ trang (ta / ngươi, huynh / đệ)",
                DefaultTone: "Cổ trang kiếm hiệp; đồng môn/bằng hữu gọi huynh/đệ, tỷ/muội; đối thủ hoặc người lạ dùng ta/ngươi hoặc tại hạ/các hạ.",
                DefaultSelfPronoun: "ta",
                DefaultAddressPronoun: "ngươi",
                HonorificRules: "-sama/-dono: các hạ/đại nhân/tiền bối; -senpai: sư huynh/sư tỷ; -san: huynh/tỷ/cô nương/công tử tùy bối cảnh.",
                Description: "Phù hợp tiên hiệp, kiếm hiệp, RPG cổ trang.")
        };

    public static IReadOnlyList<GenrePresetDefinition> All { get; } = new[]
    {
        Presets[School],
        Presets[ModernPolite],
        Presets[Wuxia]
    };

    public static GenrePresetDefinition? TryGet(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
            return null;

        return Presets.TryGetValue(presetId.Trim(), out var preset) ? preset : null;
    }
}
