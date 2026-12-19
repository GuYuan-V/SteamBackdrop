namespace SteamMhConfigTool;

// The desktop client hosts all of these destinations in the same HWND.
// Routes are fixed Steam commands. No URL, account name or ID comes from the draft.
internal sealed record SteamPage(string Key, string Title, int Tab, string Uri, params string[] Terms)
{
    public string TabName => Tab switch { 1 => "商店", 2 => "库", 3 => "社区", _ => "个人资料" };
    public bool IsWeb => Tab != 2;

    public static readonly SteamPage[] All =
    [
        new("page.store", "商店", 1, "steam://url/StoreFrontPage", ".StoreSale", ".salepg_storenav"),
        new("page.library", "游戏库", 2, "steam://open/library", ".LibraryDisplaySize"),
        new("page.community", "社区", 3, "steam://url/CommunityHome", ".SteamCommunityPublishedFile", "--library-communityfeed-"),
        new("page.profile", "个人资料", 4, "steam://url/SteamIDMyProfile", "#header_profile", ".miniProfileHoverInner"),
        new("page.downloads", "下载", 2, "steam://open/downloads", "downloads-"),
        new("page.wishlist", "愿望单", 1, "steam://url/UserWishlist", ".WishlistButton"),
        new("page.points", "点数商店", 1, "steam://url/PointsShop"),
        new("page.explore", "探索队列", 1, "steam://url/StoreExplore"),
        new("page.news", "新闻", 1, "steam://url/NewsHomePage", "--news-"),
        new("page.charts", "排行榜", 1, "steam://url/StoreStats"),
        new("page.workshop", "创意工坊", 3, "steam://url/SteamWorkshop", ".Workshop"),
        new("page.market", "社区市场", 3, "steam://url/CommunityMarket"),
        new("page.discussions", "讨论区", 3, "steam://url/SteamDiscussions"),
        new("page.activity", "好友动态", 4, "steam://url/SteamIDFriendsPage"),
        new("page.groups", "我的组", 4, "steam://url/SteamIDGroupsPage"),
        new("page.badges", "徽章", 4, "steam://url/SteamIDBadgePage"),
        new("page.inventory", "库存", 4, "steam://url/CommunityInventory"),
        new("page.content", "我的内容", 4, "steam://url/CommunityScreenshots", ".ScreenshotManager"),
    ];

    public static SteamPage? Find(string? key) => Array.Find(All, page => page.Key == key);
}
