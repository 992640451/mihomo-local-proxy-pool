import { useState } from "react";
import { GlobeHemisphereEast } from "@phosphor-icons/react";
import { regionCode } from "../../shared/regions.js";

// Vite emits local, hashed assets. Only flags actually rendered are requested.
const files = import.meta.glob("../assets/round-flags/*.svg", {
  eager: true,
  import: "default",
  query: "?no-inline",
});

export function RegionFlag({ code }) {
  const [failed, setFailed] = useState(null);
  const key = regionCode(code).toLowerCase();
  const src = files[`../assets/round-flags/${key}.svg`];
  if (!src || failed === src) {
    return <GlobeHemisphereEast className="region-flag" aria-hidden="true" />;
  }
  return <img className="region-flag" src={src} alt="" onError={() => setFailed(src)} />;
}
