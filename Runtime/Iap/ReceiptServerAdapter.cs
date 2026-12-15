using System;
using System.Collections.Generic;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Checks receipts on your own server. A ready-made one is in Docs~/receipt-server.</summary>
    [GameCoreSettings("Packages/Services", Order = 83, Title = "Receipt Server")]
    [CreateAssetMenu(menuName = "GameCore/Services/Receipt Server", fileName = "ReceiptServerAdapter")]
    public sealed class ReceiptServerAdapter : ServicesAdapter
    {
        [Tooltip("https address that receives the receipt.")]
        public string Url;
        [Min(1)] public float TimeoutSeconds = 15f;
        [Tooltip("The Editor's test store has no real receipts, so a server would refuse every purchase.")]
        public bool SkipInEditor = true;

        public override void Install(ServiceContainer container)
        {
            if (SkipInEditor && Application.isEditor) return;
            container.RegisterSingleton<IReceiptValidator>(_ => new WebReceiptValidator(Url, TimeoutSeconds));
        }

        public override void Validate(List<ServicesProblem> problems)
        {
            if (string.IsNullOrWhiteSpace(Url))
                problems.Add(new ServicesProblem(ProblemLevel.Error, "The address is empty, so no purchase could be delivered."));
            else if (!IsHttps(Url))
                problems.Add(new ServicesProblem(ProblemLevel.Error, "The address must start with https://."));
        }

        internal static bool IsHttps(string url) =>
            Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps;
    }
}
