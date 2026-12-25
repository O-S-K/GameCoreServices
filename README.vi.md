# GameCore Services

[English](README.md) · **Tiếng Việt**

Consent, quảng cáo, mua hàng trong game, gói ưu đãi, remote config, analytics, báo lỗi crash và vận hành cho game dùng [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework).
Code game chỉ gọi một bộ interface; mỗi SDK nằm sau một adapter nhỏ, nên đổi mạng quảng cáo không phải sửa game.

> **Trạng thái: 0.3.0.** Đã có adapter: Google UMP, AdMob, AppLovin MAX, Unity IAP 5, Firebase (Analytics, Crashlytics, Remote Config), AppsFlyer, Facebook, TikTok, Google Play Review, Unity Mobile Notifications.
> **Đã thử trên một điện thoại Android** (IL2CPP, arm64): AdMob với quảng cáo test của Google, Firebase Analytics và Remote Config; Crashlytics khởi động và ghi nhận lỗi.
> **Chưa thử trên máy thật:** form consent châu Âu, mua hàng thật, MAX, AppsFlyer, Facebook, TikTok, hộp thoại đánh giá và thông báo. Chưa build bản iOS nào.
> Trong Editor và Development build, SDK nào thiếu thì được giả lập; ở bản Release thì tính năng đó tắt.

## Yêu cầu
- Unity 2022.3+ (đã kiểm trên Unity 6000.3)
- `com.gamecore.framework` 0.9.0 và UniTask

## Cài đặt
1. Mở **GameCore > Services > Control Panel** rồi bấm **Create settings and use the installed SDKs**. Nút này thêm luôn adapter cho từng SDK tìm thấy.
2. Điền các mã. Trang **Setup** liệt kê chỗ còn thiếu và mở đúng asset cần sửa. Xem [Adapter cho SDK](#adapter-cho-sdk).
3. Thêm **GameCore > Game Services Installer** cạnh `AppBootstrapper` rồi gán file settings.
4. Khởi động dịch vụ ở màn hình loading:

```csharp
protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
{
    // Load save của người chơi trước, rồi mới khai báo cách trao vật phẩm đã mua.
    Core.Get<IIapService>().OnGiveItem(GiveItemAsync);

    var pipeline = new AsyncBootPipeline(Core.Events, Core.Log);
    Core.Get<GameServicesBoot>().AddTo(pipeline);
    await pipeline.RunAsync(ct: ct);
}
```

Thứ tự khởi động: **consent → remote config + analytics + báo lỗi crash → quảng cáo và store chạy ngầm**. Chỉ có form consent được
giữ màn hình loading; SDK nào cũng có giới hạn thời gian.

## Control Panel
Cũng là trang **Services** trong GameCore Hub.

| Trang | Dùng để |
|---|---|
| Setup | Xem SDK đã cài, mã còn thiếu và các lỗi khác |
| Placements, Products, Offers, Experiments | Bảng có tìm kiếm, chi tiết và đoạn code để chép |
| Remote Config | Giá trị mặc định, và giá trị ghi đè khi đang chơi |
| Rules | Nhịp quảng cáo, quảng cáo giữa trận, sự kiện doanh thu, xin đánh giá, cập nhật, thông báo, kết nối mạng |
| Live | Khi đang Play: vì sao quảng cáo bị chặn, nút thử và nhật ký sự kiện |

Bản Release bị dừng build khi settings có lỗi, ví dụ thiếu ad unit id. Development build chỉ ghi log.
Trên điện thoại, thêm **GameCore > Services Debug Panel** vào scene: bảng này hiện các thông tin trên trong Development build và tự xoá ở bản Release.

## Quảng cáo

```csharp
var ads = Core.Get<IAdsService>();
ads.PlayerLevel = level;

reviveButton.interactable = ads.CanShow(AdFormat.Rewarded, "revive_player");
ads.ShowRewarded("revive_player", status =>
{
    if (status == AdStatus.Rewarded) Revive();
    else if (status == AdStatus.NotReady) ShowToast("Chưa có quảng cáo, thử lại sau");
});

ads.ShowInterstitial("level_end", _ => LoadNextLevel()); // status nào cũng đi tiếp
```

| `AdStatus` | Nghĩa |
|---|---|
| `Rewarded` | Đã xem hết: trao thưởng |
| `Closed` | Đã hiện và đã đóng, không có thưởng |
| `NotReady` | Chưa tải xong hoặc bị luật chặn; `ads.GetBlockReason` cho biết lý do |
| `Failed` | Quảng cáo không mở được |

- Callback chạy đúng một lần trên main thread. Các dòng nằm sau lệnh gọi không chờ callback. Nếu object có thể bị hủy trong lúc chờ, bắt đầu bằng `if (this == null) return;`.
- Hàm callback nào cũng có bản `Async` để dùng với `await` và nhận kết quả đầy đủ, ví dụ `ShowRewardedAsync`.

- **App open:** ở màn hình loading, `ads.ShowAppOpen("app_start", 4f, _ => EnterGame());`.
  Bật *App Open On Resume* để hiện khi người chơi quay lại game. Không hiện sau quảng cáo, cửa sổ thanh toán hoặc form consent;
  đặt `HoldAppOpenOnResume` khi game mở bảng chia sẻ hoặc trình duyệt.
- **Banner, MREC, native:** `ads.ShowView(AdFormat.Native, "shop", AdViewLayout.Over(slot))` và `ads.HideView(AdFormat.Native)`. Tự thử lại
  cho tới khi bị ẩn. SDK vẽ chúng đè lên mọi UI của Unity, nên hãy ẩn đi khi mở popup.
- Loại quảng cáo nào để trống ad unit id thì tắt.
- Lệnh gọi nào cũng phải có placement. Mỗi placement đặt được thời gian chờ và giới hạn mỗi phiên riêng trong settings.
- Interstitial tuân theo khoảng giãn cách (tính cả rewarded), level bắt đầu và thời gian chờ đầu phiên.
- **Nhịp theo level:** đặt luật kiểu "từ level 3: cách 90 giây và cứ 2 level một lần; từ level 10: cách 60 giây". Gọi `ads.LevelFinished()` sau mỗi level.
  Remote config thay được toàn bộ bằng một dòng: `ad_schedule` = `3:90:2;10:60:1` (từ level : số giây : cứ mấy level).
- **Quảng cáo giữa trận:** với level dài, `Core.Get<IAdBreakService>().Start()` hiện interstitial sau mỗi vài phút chơi, luôn đếm ngược trước.
  Đặt `Hold` khi đánh boss. Component **Ad Break Countdown** hiện số đếm lên một label.
- **Popup và banner:** gắn component **Hide Ads While Open** lên popup thì banner và native tự ẩn khi popup mở, đóng lại thì hiện đúng quảng cáo cũ, không phải tải lại.
  Trong code: `using (ads.HideViewsWhile()) { ... }`. **Banner Area** chừa chỗ cho banner và làm được nền cho nó; `ads.GetViewHeight(AdFormat.Banner)` cho chiều cao tính bằng pixel.
- **Máy yếu:** máy có RAM từ 2200 MB trở xuống sẽ tải quảng cáo toàn màn hình lần lượt từng cái. Có thể tắt hẳn vài loại trên các máy này. Đổi ngưỡng từ xa bằng `ad_weak_device_ram`.
- **Giá sàn (AdMob):** các ad unit có giá sàn cao được thử trước, rồi mới tới unit thường. MAX tự làm việc này.
- Component **Ad Slot** giữ quảng cáo native hoặc MREC trên một ô UI. `FullScreenNativeAd.ShowAsync("placement")` hiện native toàn màn hình kèm nút đóng.
- *Reward With Interstitial* trả thưởng cho interstitial khi chưa có rewarded. **Mặc định tắt: AdMob và nhiều mạng khác cấm việc này** và có thể khoá tài khoản.
- Load thất bại thì thử lại sau 2s, 4s, 8s... tối đa 64s.
- Thời gian và âm thanh dừng khi quảng cáo mở, rồi trở về đúng trạng thái trước đó, nên menu Pause đang mở vẫn giữ game dừng.

### Thử nghiệm A/B
Một thử nghiệm chia người chơi thành các nhóm nhận giá trị remote config khác nhau. Mỗi người giữ nguyên nhóm, và analytics nhận nhóm qua
user property `exp_<id>`. Đặt `exp_<id>_enabled` = `false` để dừng từ xa.

### Sự kiện doanh thu
`IRevenueTracker` cộng dồn doanh thu quảng cáo của từng người chơi. Cứ đủ 0,01 USD thì gửi một sự kiện, và gửi thêm một sự kiện ở mỗi mốc bạn đặt, để chiến dịch
quảng cáo tìm được người chơi có giá trị như vậy. Chỉ tính doanh thu được báo bằng USD.

## Mua hàng trong game

```csharp
async UniTask<bool> GiveItemAsync(IapPurchase purchase)
{
    if (save.Transactions.Contains(purchase.TransactionId)) return true; // đã trao rồi
    if (purchase.Product.Id == "gems_100") save.Gems += 100;
    save.Transactions.Add(purchase.TransactionId);
    return await Core.Storage.SaveAsync("profile", save);   // chỉ true khi đã ghi xuống đĩa
}

Core.Get<IIapService>().Purchase("gems_100", status =>            // chỉ để hiện thông báo
{
    if (status == BuyStatus.Success) RefreshGems();
    else if (status == BuyStatus.Pending) ShowToast("Đang xử lý, vật phẩm sẽ được trao sau");
    else if (status == BuyStatus.NotReady) ShowToast("Không kết nối được cửa hàng");
    else if (status == BuyStatus.Failed) ShowToast("Mua không thành công");
});
```

`BuyStatus`: `Success`, `Pending` (trao sau qua `OnGiveItem`), `Cancelled`, `NotReady` (không kết nối được store), `Failed`.

- Chỉ xác nhận với store sau khi hàm của bạn trả về true. Nếu game crash, giao dịch quay lại ở lần mở sau.
- **Lưu mã giao dịch trong cùng file save với vật phẩm** như trên. Việc này chặn nốt trường hợp game bị tắt ngay sau khi save.
- **Kiểm biên lai:** thêm adapter *Receipt Server* với địa chỉ server của bạn. Có sẵn mẫu Cloudflare Worker cho Google Play và App Store ở
  [Docs~/receipt-server](Docs~/receipt-server/README.md); mẫu này chưa thử với store thật. Server không trả lời thì giao dịch chờ và được kiểm lại sau.
- Sản phẩm đánh dấu *Removes Ads* sẽ tắt interstitial và banner khi còn sở hữu hoặc còn hạn thuê bao, giữ lại rewarded.
- **Hoàn tiền:** sản phẩm vĩnh viễn như `no_ads` bị thu lại khi store không liệt kê nó trong ba lần mở game liên tiếp, vì lỗi của Google Play có thể trông như danh sách rỗng. Khi đó có event `OwnershipChanged`; hãy mở khoá các món này bằng `IsOwned`, đừng chỉ dựa vào save của game.
- Nếu store không trả lời, sau hai phút `Purchase` báo `Pending` và người chơi mua lại được. Giao dịch đến muộn vẫn được trao.

### Gói thuê bao
```csharp
if (iap.TryGetSubscription("vip", out IapSubscription vip)) Show(vip.ExpiresAtUtc, vip.IsFreeTrial, vip.IsCancelled);
iap.SubscriptionChanged += id => RefreshVip(iap.IsSubscribed(id));
```
Cho quyền lợi khi `IsSubscribed` là true, đừng cho trong hàm trao vật phẩm. Khi không hỏi được store hoặc store không liệt kê gói, gói vẫn có hiệu lực tới ngày hết hạn cộng thêm một ngày. Gói kết thúc sớm hơn nếu thiếu trong ba lần mở game liên tiếp, ví dụ sau khi hoàn tiền.
Trên Google Play, ngày hết hạn được ước tính trên máy; cần chính xác thì dùng server kiểm biên lai.

### Ưu đãi có thời hạn
```csharp
var offers = Core.Get<IOfferService>();
if (offers.TryGetPrices("starter", out OfferPrices p))
    Show(p.Price.PriceText, p.HasDiscount ? p.Original.PriceText : "", p.DiscountPercent, offers.GetTimeLeft("starter"));
offers.Buy("starter", status => { if (status == BuyStatus.Success) CloseOffer(); });
```
Ưu đãi bắt đầu ở một level hoặc bằng `TryStart`, tự kết thúc và quay lại sau một thời gian. Giá gạch ngang là giá của một sản phẩm khác đang
bán thật trên store, nên mức giảm không bao giờ là số bịa. Chỉnh lùi giờ máy không kéo dài được ưu đãi.

## Vận hành

```csharp
Core.Get<IReviewService>().Rate("level_10_won");                        // chỉ hỏi khi luật cho phép

var update = Core.Get<IAppUpdateService>();
if (update.ShouldPrompt) ShowUpdatePopup(canClose: update.State != AppUpdateState.Required);

Core.Get<INotificationService>().RequestPermission(allowed => toggle.isOn = allowed); // hãy giải thích lợi ích trước
Core.Get<IConnectivityService>().CheckInternet(online => offlineIcon.SetActive(!online));
Core.Get<IConnectivityService>().Changed += online => offlineIcon.SetActive(!online);
int day = Core.Get<ISessionService>().DaysSinceInstall;
```

- **Cập nhật** do remote config điều khiển: bản thấp hơn `update_min_version` bắt buộc cập nhật, bản thấp hơn `update_latest_version` chỉ được mời.
- **Thông báo** được hẹn khi người chơi rời game và huỷ khi họ quay lại. Viết nội dung ở trang *Rules*.
- **Kết nối mạng** gửi một yêu cầu nhỏ tới `gstatic.com` sau khi khởi động. Đặt địa chỉ khác ở nơi không vào được Google.
- `review_enabled` và `notifications_enabled` tắt hai tính năng đó từ xa.


## Remote config

```csharp
float speed = Core.Get<IRemoteConfigService>().GetFloat("enemy_speed", 3.5f);
```

Thứ tự tìm giá trị: vừa tải → đã lưu từ phiên trước → mặc định trong settings → giá trị dự phòng trong lệnh gọi. Câu trả lời đến muộn
hơn giới hạn chờ sẽ dùng cho lần mở sau, nên giá trị không đổi giữa chừng khi đang chơi.

Các key phần quảng cáo tự đọc: `ads_enabled`, `interstitial_interval`, `interstitial_start_level`, `interstitial_first_delay`,
`app_open_on_resume`, `app_open_interval`, `ad_schedule`, `ad_events_detail`, `ad_weak_device_ram`, `ad_break_enabled`, `ad_break_interval`, `ad_<placement>_enabled`.

## Analytics và báo lỗi crash

```csharp
var analytics = Core.Get<IAnalyticsService>();
analytics.LevelStart(5);
analytics.LevelFail(5, seconds: 42f, reason: "no_hp");
analytics.LevelComplete(6, seconds: 94.5f, stars: 3, ("score", 15400), ("boosters", 2));

// Sự kiện riêng: tham số tuỳ ý, gồm chữ, số hoặc đúng/sai
analytics.Log("boss_result", new EventParams
{
    ["boss"] = "golem",
    ["win"] = false,
    ["hp_percent"] = 18
});

// Viết một dòng, ít rác bộ nhớ hơn: dùng cho sự kiện gửi thường xuyên lúc đang chơi
analytics.Log("boss_result", ("boss", "golem"), ("win", false), ("hp_percent", 18));

analytics.CurrencySpent("gold", 200, sink: "upgrade_gun", balance: save.Gold);

Core.Get<ICrashService>().SetKey("level", "5");
```

- **Tham số gắn vào mọi sự kiện:** đặt một lần bằng `analytics.SetCommonParameter(("screen", "shop"))`. Package tự thêm `player_level` và `session_no`.
- Package tự gửi: `ad_show`, `ad_reward`, `ad_show_failed` (`ad_format`, `placement`, `reason`), `iap_start`, `iap_success`, `iap_fail` (`product`, `product_type`, `price`, `currency`, `reason`),
  `offer_start`, `offer_purchase` (`offer`, `product`, `price`, `currency`, `discount`), `offer_expire`.
- **Mất doanh thu quảng cáo ở đâu:** `ad_loaded`, `ad_load_failed`, `ad_not_ready` (người chơi bấm nút mà chưa có quảng cáo), `ad_view`, `ad_closed` (`watch_sec`, `rewarded`).
  Tắt bằng ô *Detailed Events* hoặc key từ xa `ad_events_detail`.
- **Thuộc tính người chơi** do package tự đặt: `active_days`, `ads_watched`, `rewarded_watched`, `iap_count`, `device_tier`, `session_count`, `days_since_install`, `install_date`. Game đọc các số này qua `IPlayerStats`.
- **Nguồn người chơi:** khi có AppsFlyer, `IAttributionService.Data` cho biết mạng quảng cáo, campaign, nhóm quảng cáo và creative. Các SDK khác nhận chúng dưới tên `ua_network`, `ua_campaign`, `ua_adgroup`, `ua_creative`.
- **Chọn nơi nhận sự kiện:** ở trang *Rules*, cho một SDK chỉ nhận vài sự kiện, ví dụ AppsFlyer chỉ nhận `iap_*` và `level_10`. Doanh thu quảng cáo và mua hàng thì chỉnh trong adapter của SDK đó.
- Trong Google Analytics, tham số chỉ vào báo cáo sau khi bạn khai báo ở **Admin > Custom definitions**. Trang Realtime thì xem được ngay.
- Sự kiện gửi trước khi SDK sẵn sàng được xếp hàng chờ. Người chơi không đồng ý thì bị bỏ.
- Mỗi provider khai báo muốn nhận gì (`Events`, `AdRevenue`, `Purchases`). Bỏ phần SDK đã tự gửi, nếu không doanh thu bị tính hai lần.
- Cảnh báo và lỗi trong log GameCore được đính kèm vào báo cáo crash.

## Adapter cho SDK
Cài SDK theo hướng dẫn của hãng. Package tự nhận ra và chỉ biên dịch adapter tương ứng.

| Adapter | Đã kiểm với | Ghi chú |
|---|---|---|
| Google Consent (UMP) | Google Mobile Ads 11.2.0 | Đọc riêng từng lựa chọn (analytics, dữ liệu quảng cáo, cá nhân hóa), không chỉ "được xin quảng cáo" |
| AdMob | Google Mobile Ads 11.2.0 | Interstitial, rewarded, app open, banner, MREC, native. Trong Editor, native chỉ có khung xem trước. Development build dùng quảng cáo test của Google; quảng cáo đã tải được thay trước khi hết hạn |
| AppLovin MAX | 9.7.1 | Interstitial, rewarded, app open, banner, MREC. Tắt luồng privacy riêng của MAX trong Integration Manager, nếu không người chơi thấy hai form. UMP cần plugin Google Mobile Ads. Editor không vẽ MREC |
| Unity IAP | 5.2.1 (cần từ 5.0) | Sản phẩm lấy từ Game Services settings |
| Firebase Analytics | 13.11.0 | Doanh thu quảng cáo mặc định tắt: AdMob liên kết với Firebase đã tự chia sẻ |
| Firebase Crashlytics | 13.11.0 | |
| Firebase Remote Config | 13.11.0 | |
| AppsFlyer | 6.18.1 | Tắt gửi giao dịch nếu bạn dùng Purchase Connector |
| Facebook | 19.0.1 | Doanh thu quảng cáo và giao dịch mặc định tắt: Meta có thể tự ghi cả hai |
| TikTok | 1.7.2 | Cài SDK xong thì import sample **TikTok Adapter**. Không gửi doanh thu quảng cáo: TikTok chỉ công bố cấu trúc cho đối tác. Trong Editor chỉ ghi log |
| Google Play Review | 1.8.4 | Store quyết định có hiện hộp thoại hay không. iOS không cần SDK |
| Mobile Notifications | 2.5.0 (cần từ 2.1) | Tắt *Request Authorization on App Launch* trong Project Settings. Phần iOS chưa được biên dịch |
| Receipt Server | không cần SDK | Địa chỉ phải bắt đầu bằng `https://` |
| Hộp thoại theo dõi iOS | chưa build thử iOS | Không cần SDK thêm. Viết câu giải thích hiện trong hộp thoại; bản build tự thêm vào Info.plist |

- Bình thường Firebase và Facebook thu thập ngay khi mở app. Bản build có adapter của chúng sẽ tắt việc này cho tới khi người chơi đồng ý.
- Chỉ dùng một `IAdsProvider`: AdMob hoặc MAX, không dùng cả hai. Với MAX, chọn *Mediation* là `ApplovinMax` trong adapter AppsFlyer và bật gửi doanh thu quảng cáo trong adapter Firebase.
- **Hãy gỡ SDK khi Unity đang mở.** Nếu đã xóa lúc Unity đóng, project sẽ báo lỗi biên dịch: xóa `GAMECORE_SDK_...` tương ứng trong
  **Player Settings > Scripting Define Symbols** của từng nền tảng.
- Khi store hoặc SDK đổi luật, chỉ phải sửa file của nó trong `Adapters/`. Trước mỗi lần phát hành, nên kiểm lại phần consent với người phụ trách quyền riêng tư.

### Tự viết adapter
Viết class theo interface rồi đăng ký từ một asset `ServicesAdapter` hoặc thẳng vào container, trước hay sau đều được.

| SDK | Interface |
|---|---|
| Consent | `IConsentProvider` (thêm `ITrackingPermissionProvider` cho hộp thoại của iOS) |
| Quảng cáo hoặc mediation | `IAdsProvider` |
| Store | `IIapProvider` |
| Remote config | `IRemoteConfigProvider` |
| Analytics hoặc attribution | `IAnalyticsProvider`, đăng ký bằng `container.RegisterCollectionItem<IAnalyticsProvider>(...)` |
| Báo lỗi crash | `ICrashProvider` |

Callback có thể đến từ bất kỳ luồng nào: dịch vụ tự quay về main thread trước khi gọi code game.

Bản Release không có `IConsentProvider` thì quảng cáo và analytics luôn tắt. Nếu game xin consent bằng cách khác, tự đăng ký
`AlwaysAllowedConsentProvider`.

## Thử các trường hợp lỗi
Trong Editor, đặt `SimulatedServices.AdsFailToLoad`, `PlayerClosesRewardedEarly` hoặc `PurchaseOutcome`, hoặc import sample **Services Playground**.

## License
[MIT](LICENSE.md)
