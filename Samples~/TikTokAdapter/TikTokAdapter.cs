using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore;
using GameCore.Kernel;
using GameCore.Services;
using SDK;
using UnityEngine;

/// <summary>
/// TikTok Business SDK (app events). It is a sample because TikTok's scripts have no assembly definition, so a package cannot
/// reference them: import the TikTok SDK first, then this sample, and keep this file outside any assembly definition.
/// </summary>
[GameCoreSettings("Packages/Services", Order = 80, Title = "TikTok")]
[CreateAssetMenu(menuName = "GameCore/Services/TikTok", fileName = "TikTokAdapter")]
public sealed class TikTokAdapter : ServicesAdapter
{
    [Serializable]
    public struct App
    {
        [Tooltip("Package name (Android) or App Store id (iOS).")]
        public string AppId;
        [Tooltip("From TikTok Events Manager.")]
        public string TikTokAppId;
        [Tooltip("From TikTok Events Manager. It is readable inside the built app, so never put another key here.")]
        public string AccessToken;
    }

    public App Android;
    public App IOS;
    [Tooltip("Send purchases from the game and switch off TikTok's automatic purchase tracking, so they are counted once.")]
    public bool SendPurchases = true;
    [Tooltip("Development builds only: events appear in TikTok's test events and are not counted.")]
    public bool DebugMode = true;

    public override void Install(ServiceContainer container) =>
        container.RegisterCollectionItem<IAnalyticsProvider>(_ => new TikTokProvider(this));
}

internal sealed class TikTokProvider : IAnalyticsProvider
{
    private readonly TikTokAdapter _settings;

    public TikTokProvider(TikTokAdapter settings) => _settings = settings;

    public string Name => "TikTok";

    // Ad revenue is left out: TikTok documents its format only to partners. Add it here once you have that document.
    public AnalyticsFeatures Features => _settings.SendPurchases ? AnalyticsFeatures.Events | AnalyticsFeatures.Purchases : AnalyticsFeatures.Events;

    public async UniTask InitializeAsync(ConsentState consent, CancellationToken ct)
    {
#if UNITY_IOS
        TikTokAdapter.App app = _settings.IOS;
#else
        TikTokAdapter.App app = _settings.Android;
#endif
        if (string.IsNullOrWhiteSpace(app.TikTokAppId)) throw new InvalidOperationException("The TikTok app id is empty.");

        TikTokAdapter.App a = _settings.Android, i = _settings.IOS;
        TikTokConfig config = string.IsNullOrWhiteSpace(app.AccessToken)
            ? new TikTokConfig(i.AppId, i.TikTokAppId, a.AppId, a.TikTokAppId)
            : new TikTokConfig(i.AccessToken, i.AppId, i.TikTokAppId, a.AccessToken, a.AppId, a.TikTokAppId);
        if (_settings.SendPurchases) config.DisablePayTrack();
        if (!consent.AdUserDataAllowed) config.OpenLimitedDataUse();
        if (_settings.DebugMode && SimulatedServices.Allowed) config.OpenDebugMode();

#if UNITY_EDITOR
        // In the Editor the SDK calls the Android or iOS library of the selected platform and fails, so events are only logged.
        await UniTask.CompletedTask;
#else
        var done = new UniTaskCompletionSource<string>();
        TikTokBusinessSDK.InitializeSdk(config, (ok, code, message) => done.TrySetResult(ok ? null : $"{code}: {message}"));
        string error = await done.Task.AttachExternalCancellation(ct);
        await UniTask.SwitchToMainThread();
        if (error != null) throw new InvalidOperationException(error);
#endif
    }

    private static void Track(TikTokBaseEvent e)
    {
#if UNITY_EDITOR
        Debug.Log("[TikTok, not sent from the Editor] " + string.Join(", ", e.getEventParams()));
#else
        TikTokBusinessSDK.TrackTTEvent(e);
#endif
    }

    // The SDK cannot be stopped while it runs. Events from the game stop at once; its automatic events stop at the next launch.
    public void SetConsent(ConsentState consent) { }

    public void LogEvent(string name, IReadOnlyList<AnalyticsParam> parameters)
    {
        var values = new Dictionary<string, object>(parameters.Count);
        for (int i = 0; i < parameters.Count; i++)
        {
            AnalyticsParam p = parameters[i];
            values[p.Key] = p.Kind switch
            {
                AnalyticsValueKind.Integer => p.Integer,
                AnalyticsValueKind.Number => p.Number,
                _ => p.Text
            };
        }
        Track(new TikTokBaseEvent(name, values, Guid.NewGuid().ToString("N")));
    }

    public void LogPurchase(in PurchaseRevenue purchase)
    {
        // The transaction id as event id lets TikTok drop duplicates, also against events sent from a server.
        var e = new TikTokPurchaseEvent(purchase.TransactionId);
        e.SetContentId(purchase.ProductId);
        e.SetValue(purchase.Price);
        e.AddProperty("currency", purchase.Currency);
        Track(e);
    }

    public void SetUserId(string userId)
    {
#if !UNITY_EDITOR
        TikTokBusinessSDK.Identify(userId, null, null, null);
#endif
    }

    public void LogAdRevenue(in AdRevenue revenue) { }
    public void SetUserProperty(string name, string value) { }
}
