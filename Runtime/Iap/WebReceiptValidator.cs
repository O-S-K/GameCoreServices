using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Services
{
    /// <summary>
    /// Asks a server: POST of <see cref="Request"/> as JSON, answered by 200 and {"valid":true} or {"valid":false}. Every
    /// other answer means "ask again later", so a broken server delays an item but never refuses a paying player.
    /// </summary>
    public sealed class WebReceiptValidator : IReceiptValidator
    {
        [Serializable]
        internal sealed class Request
        {
            public string platform;
            public string appId;
            public string productId;
            public string storeProductId;
            public string productType;
            public string transactionId;
            public string receipt;
        }

        private static readonly Regex Answer = new("^\\s*\\{[\\s\\S]*\"valid\"\\s*:\\s*(true|false)\\s*[,}]", RegexOptions.CultureInvariant);

        private readonly string _url;
        private readonly float _timeoutSeconds;

        public WebReceiptValidator(string url, float timeoutSeconds = 15f)
        {
            _url = url?.Trim();
            _timeoutSeconds = timeoutSeconds;
        }

        public async UniTask<ReceiptVerdict> ValidateAsync(IapPurchase purchase, CancellationToken ct)
        {
            // A receipt is proof of payment, so it never travels unencrypted.
            if (!ReceiptServerAdapter.IsHttps(_url)) return ReceiptVerdict.Unavailable;
            await UniTask.SwitchToMainThread(ct);

            using var request = new UnityWebRequest(_url, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(CreateBody(purchase))),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = Mathf.Max(1, Mathf.CeilToInt(_timeoutSeconds)),
                redirectLimit = 0
            };
            request.SetRequestHeader("Content-Type", "application/json");

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone) await UniTask.Yield(PlayerLoopTiming.Update, ct);
            return request.result == UnityWebRequest.Result.Success
                ? Read(request.responseCode, request.downloadHandler.text)
                : ReceiptVerdict.Unavailable;
        }

        internal static string CreateBody(IapPurchase purchase) => JsonUtility.ToJson(new Request
        {
#if UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX
            platform = "apple",
#else
            platform = "google",
#endif
            appId = Application.identifier,
            productId = purchase.Product?.Id ?? "",
            storeProductId = purchase.StoreProductId,
            productType = (purchase.Product?.Type ?? IapProductType.Consumable).ToString(),
            transactionId = purchase.TransactionId,
            receipt = purchase.Receipt
        });

        internal static ReceiptVerdict Read(long code, string body)
        {
            if (code != 200 || string.IsNullOrEmpty(body)) return ReceiptVerdict.Unavailable;
            Match m = Answer.Match(body);
            if (!m.Success || !body.TrimEnd().EndsWith("}", StringComparison.Ordinal)) return ReceiptVerdict.Unavailable;
            return m.Groups[1].Value == "true" ? ReceiptVerdict.Valid : ReceiptVerdict.Invalid;
        }
    }
}
