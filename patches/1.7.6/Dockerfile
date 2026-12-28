FROM ghcr.io/992640451/mihomo-local-proxy-pool@sha256:187f76a12a61958533917a1732df202051e422f47799a0c85a4b0f63fb2d02d5 AS release
FROM release AS patched
USER root
COPY patches/1.7.6/apply.mjs patches/1.7.6/check.mjs ./
COPY server/browser/roxyClient.mjs ./server/browser/
RUN --network=none --mount=type=tmpfs,target=/tmp node apply.mjs && node check.mjs

FROM release
COPY --from=patched /app/server/subscriptions/ziyoumao.mjs /app/server/subscriptions/store.mjs ./server/subscriptions/
COPY --from=patched /app/server/browser/roxyClient.mjs ./server/browser/
