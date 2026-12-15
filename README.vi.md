# GameCore Services

[English](README.md) · **Tiếng Việt**

Consent, quảng cáo, mua hàng trong game, remote config, analytics và báo lỗi crash cho game dùng [GameCoreFramework](https://github.com/O-S-K/GameCoreFramework).
Code game chỉ gọi một bộ interface; mỗi SDK nằm sau một adapter nhỏ, nên đổi mạng quảng cáo không phải sửa game.

> **Trạng thái: 0.1.0.** Đã có adapter: Google UMP, AdMob, AppLovin MAX, Unity IAP 5, Firebase (Analytics, Crashlytics, Remote Config), AppsFlyer, Facebook, TikTok.
> Chưa chạy thử trên máy thật.
> Trong Editor và Development build, SDK nào thiếu thì được giả lập; ở bản Release thì tính năng đó tắt.

## Yêu cầu
- Unity 2022.3+ (đã kiểm trên Unity 6000.3)
- `com.gamecore.framework` 0.9.0 và UniTask

## Cài đặt
1. Tạo file settings: **Create > GameCore > Services > Game Services Settings** (cũng có ở trang Hub *Packages › Services*).
2. Thêm **GameCore > Game Services Installer** cạnh `AppBootstrapper` rồi gán file settings.
3. Tạo một asset cho mỗi SDK bạn dùng (**Create > GameCore > Services > ...**) rồi thêm vào **Adapters** trong settings. Xem [Adapter cho SDK](#adapter-cho-sdk).
4. Khởi động dịch vụ ở màn hình loading:

```csharp
protected override async UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)
{
    // Load save của người chơi trước, rồi mới khai báo cách trao vật phẩm đã mua.
    Core.Get<IIapService>().SetDelivery(GiveItemAsync);

    var pipeline = new AsyncBootPipeline(Core.Events, Core.Log);
    Core.Get<GameServicesBoot>().AddTo(pipeline);
    await pipeline.RunAsync(ct: ct);
}
```

Thứ tự khởi động: **consent → remote config + analytics + báo lỗi crash → quảng cáo và store chạy ngầm**. Chỉ có form consent được
giữ màn hình loading; SDK nào cũng có giới hạn thời gian.

## Quảng cáo

```csharp
var ads = Core.Get<IAdsService>();
ads.PlayerLevel = level;

reviveButton.interactable = ads.CanShow(AdFormat.Rewarded, "revive_player");
AdResult result = await ads.ShowRewardedAsync("revive_player");
if (result.Rewarded) Revive();

await ads.ShowInterstitialAsync("level_end"); // bị luật chặn thì trả về ngay; xem result.BlockReason
```

- **App open:** ở màn hình loading, `if (await ads.WaitUntilReadyAsync(AdFormat.AppOpen, "app_start", 4f)) await ads.ShowAppOpenAsync("app_start");`.
  Bật *App Open On Resume* để hiện khi người chơi quay lại game. Không hiện sau quảng cáo, cửa sổ thanh toán hoặc form consent;
  đặt `HoldAppOpenOnResume` khi game mở bảng chia sẻ hoặc trình duyệt.
- **Banner, MREC, native:** `ads.ShowView(AdFormat.Native, "shop", AdViewLayout.Over(slot))` và `ads.HideView(AdFormat.Native)`. Tự thử lại
  cho tới khi bị ẩn. SDK vẽ chúng đè lên mọi UI của Unity, nên hãy ẩn đi khi mở popup.
- Loại quảng cáo nào để trống ad unit id thì tắt.
- Lệnh gọi nào cũng phải có placement. Mỗi placement đặt được thời gian chờ và giới hạn mỗi phiên riêng trong settings.
- Interstitial tuân theo khoảng giãn cách (tính cả rewarded), level bắt đầu và thời gian chờ đầu phiên.
- Load thất bại thì thử lại sau 2s, 4s, 8s... tối đa 64s.
- Thời gian và âm thanh dừng khi quảng cáo mở, rồi trở về đúng trạng thái trước đó, nên menu Pause đang mở vẫn giữ game dừng.

## Mua hàng trong game

```csharp
async UniTask<bool> GiveItemAsync(IapPurchase purchase, CancellationToken ct)
{
    if (save.Transactions.Contains(purchase.TransactionId)) return true; // đã trao rồi
    if (purchase.Product.Id == "gems_100") save.Gems += 100;
    save.Transactions.Add(purchase.TransactionId);
    return await Core.Storage.SaveAsync("profile", save, ct: ct);          // chỉ true khi đã ghi xuống đĩa
}

IapResult result = await Core.Get<IIapService>().PurchaseAsync("gems_100");
```

- Chỉ xác nhận với store sau khi hàm của bạn trả về true. Nếu game crash, giao dịch quay lại ở lần mở sau.
- **Lưu mã giao dịch trong cùng file save với vật phẩm** như trên. Việc này chặn nốt trường hợp game bị tắt ngay sau khi save.
- Đăng ký `IReceiptValidator` để kiểm tra biên lai. Nên kiểm ở server; kiểm trên máy chỉ chặn được hack đơn giản.
- Sản phẩm đánh dấu *Removes Ads* sẽ tắt interstitial và banner, giữ lại rewarded.
- Gói thuê bao: có trao khi mua, nhưng còn hạn hay không phải hỏi store hoặc server của bạn.

## Remote config

```csharp
float speed = Core.Get<IRemoteConfigService>().GetFloat("enemy_speed", 3.5f);
```

Thứ tự tìm giá trị: vừa tải → đã lưu từ phiên trước → mặc định trong settings → giá trị dự phòng trong lệnh gọi. Câu trả lời đến muộn
hơn giới hạn chờ sẽ dùng cho lần mở sau, nên giá trị không đổi giữa chừng khi đang chơi.

Các key phần quảng cáo tự đọc: `ads_enabled`, `interstitial_interval`, `interstitial_start_level`, `interstitial_first_delay`,
`app_open_on_resume`, `app_open_interval`, `ad_<placement>_enabled`.

## Analytics và báo lỗi crash

```csharp
var analytics = Core.Get<IAnalyticsService>();
analytics.LevelStart(5);
analytics.LevelFail(5, seconds: 42f, reason: "no_hp");
analytics.CurrencySpent("gold", 200, sink: "upgrade_gun", balance: save.Gold);

Core.Get<ICrashService>().SetKey("level", "5");
```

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
