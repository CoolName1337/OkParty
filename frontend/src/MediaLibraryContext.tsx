import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from "react";
import type { MediaAssetReference } from "./ui-models";

export type MediaLibraryAsset = MediaAssetReference & { mediaUrl?: string };

type MediaLibraryContextValue = {
  assets: MediaLibraryAsset[];
  ensureLoaded: () => Promise<void>;
  upsert: (asset: MediaLibraryAsset) => void;
  remove: (assetId: string) => void;
};

const MediaLibraryContext = createContext<MediaLibraryContextValue | null>(null);

export function MediaLibraryProvider({ children }: { children: ReactNode }) {
  const [assets, setAssets] = useState<MediaLibraryAsset[]>([]);
  const [loaded, setLoaded] = useState(false);
  const request = useRef<Promise<void> | null>(null);

  const ensureLoaded = useCallback(async () => {
    if (loaded) return;
    if (request.current) return request.current;
    const pending = (async () => {
      const response = await fetch("/api/v1/media", { credentials: "include" });
      if (!response.ok) throw new Error("Не удалось загрузить медиатеку.");
      const result = await response.json() as Array<{ id: string; fileName: string; contentType: string; mediaUrl?: string }>;
      setAssets(result.map(asset => ({
        mediaAssetId: asset.id,
        fileName: asset.fileName,
        contentType: asset.contentType,
        mediaUrl: asset.mediaUrl
      })));
      setLoaded(true);
    })();
    request.current = pending;
    try { await pending; }
    finally { if (request.current === pending) request.current = null; }
  }, [loaded]);

  const upsert = useCallback((asset: MediaLibraryAsset) => {
    setAssets(current => [asset, ...current.filter(item => item.mediaAssetId !== asset.mediaAssetId)]);
  }, []);
  const remove = useCallback((assetId: string) => {
    setAssets(current => current.filter(item => item.mediaAssetId !== assetId));
  }, []);

  return <MediaLibraryContext.Provider value={{ assets, ensureLoaded, upsert, remove }}>
    {children}
  </MediaLibraryContext.Provider>;
}

export function useMediaLibrary() {
  const value = useContext(MediaLibraryContext);
  if (!value) throw new Error("MediaAssetPicker must be rendered inside MediaLibraryProvider.");
  return value;
}
