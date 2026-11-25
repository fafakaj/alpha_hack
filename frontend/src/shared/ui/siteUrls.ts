function roleUrl(path: string, configured: string | undefined, port: string) {
  const url = new URL(configured || window.location.origin);
  if (!configured && !import.meta.env.DEV) url.port = port;
  return new URL(path, url).href;
}

export const bankUrl = (path: string) => roleUrl(path, import.meta.env.VITE_BANK_URL, import.meta.env.VITE_BANK_PORT || '3001');
export const publicUrl = (path: string) => roleUrl(path, import.meta.env.VITE_PUBLIC_URL, import.meta.env.VITE_PUBLIC_PORT || '3000');
