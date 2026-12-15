using System;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>Small persistent data owned by the services (purchase ledger, cached remote config).</summary>
    public interface IServicesStore
    {
        bool TryLoad<T>(string key, out T data) where T : class;
        bool Save<T>(string key, T data) where T : class;
    }

    /// <summary>
    /// Saves through GameCore storage with <see cref="StorageOptions.Secure"/>: data is encrypted and tamper-checked
    /// when the game configured a save passphrase.
    /// </summary>
    public sealed class StorageServicesStore : IServicesStore
    {
        private readonly IStorageService _storage;
        private readonly StorageOptions _options = StorageOptions.Secure("Services");

        public StorageServicesStore(IStorageService storage) => _storage = storage ?? throw new ArgumentNullException(nameof(storage));

        public bool TryLoad<T>(string key, out T data) where T : class => _storage.TryLoad(key, out data, _options) && data != null;
        public bool Save<T>(string key, T data) where T : class => _storage.Save(key, data, _options);
    }

    /// <summary>Fallback when the game has no IStorageService.</summary>
    public sealed class PlayerPrefsServicesStore : IServicesStore
    {
        private const string Prefix = "gamecore.services.";

        public bool TryLoad<T>(string key, out T data) where T : class
        {
            data = null;
            string json = PlayerPrefs.GetString(Prefix + key, null);
            if (string.IsNullOrEmpty(json)) return false;
            try { data = JsonUtility.FromJson<T>(json); }
            catch (ArgumentException) { return false; }
            return data != null;
        }

        public bool Save<T>(string key, T data) where T : class
        {
            PlayerPrefs.SetString(Prefix + key, JsonUtility.ToJson(data));
            PlayerPrefs.Save();
            return true;
        }
    }
}
