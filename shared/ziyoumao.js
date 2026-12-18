export const ziyoumaoDatabaseLimit = 4 * 1024 * 1024
export const ziyoumaoSubscriptionHost = 'frontsubapi.miaowuppaa.com'

// Works for masked addresses on subscription cards as well as the original URL.
export function isZiyoumaoAddress(raw) {
  try {
    const url = new URL(raw)
    return url.origin === 'https://' + ziyoumaoSubscriptionHost && !url.username && !url.password
      && ['/api/v1/client/subscribe', '/api/v1/client/***'].includes(url.pathname)
      && url.searchParams.has('token')
  } catch { return false }
}
