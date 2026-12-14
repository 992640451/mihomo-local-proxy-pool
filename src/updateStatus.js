// The server already compares semantic versions, including multi-digit components.
export function releaseState(info) {
  if (!info?.latestVersion || !info.currentVersion) return 'unknown';
  if (info.hasUpdate) return 'available';
  if (info.warning || info.hasUpdate !== false) return 'unknown';
  return info.currentVersion === info.latestVersion ? 'current' : 'ahead';
}

const SUCCESS_NOTICE_MS = 10 * 60 * 1000;

export function successNoticeRemaining(job, currentVersion, now) {
  if (job?.state !== 'succeeded' || job.targetVersion !== currentVersion) return 0;
  const age = now - job.updatedAt;
  return age >= 0 && age < SUCCESS_NOTICE_MS ? SUCCESS_NOTICE_MS - age : 0;
}

// A later installation may have replaced a completed update while the tab was closed.
export function supersededUpdate(job, runningVersion) {
  return Boolean(job?.state === 'succeeded' && runningVersion && job.previousVersion &&
    runningVersion !== job.previousVersion && runningVersion !== job.targetVersion);
}
