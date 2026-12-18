import { existsSync } from 'node:fs'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { argument, readReleaseMetadata, portableMatrix } from './release-utils.mjs'

const scriptRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')

async function main() {
  const root = path.resolve(argument(process.argv, '--root', scriptRoot))
  const tag = argument(process.argv, '--tag', process.env.GITHUB_REF_NAME)
  const output = argument(process.argv, '--output')
  if (!output) throw new Error('必须通过 --output 指定发行说明文件')
  const metadata = await readReleaseMetadata(root, tag)
  const manifest = JSON.parse(await readFile(path.join(root, 'release', 'core-manifest.json'), 'utf8'))
  const repo = process.env.GITHUB_REPOSITORY || '992640451/mihomo-local-proxy-pool'
  const download = `https://github.com/${repo}/releases/download/${metadata.tag}`
  const hasDesktop = existsSync(path.join(root, 'desktop/windows', metadata.tag + '.sha256'))
  const desktop = `${download}/ProxyPortManager-${metadata.version}`
  const targets = portableMatrix(manifest).include
  const labels = { windows: 'Windows', linux: 'Linux', macos: 'macOS' }
  const rows = Object.entries(labels).flatMap(([platform, label]) => {
    const links = targets.filter(t => t.platform === platform).map(({ arch }) =>
      `[${arch}](${download}/proxy-port-manager-${metadata.tag}-${platform}-${arch}.${platform === 'windows' ? 'zip' : 'tar.gz'})`)
    return links.length ? [`| ${label} 便携版 | ${links.join(' · ')} |`] : []
  })
  const content = `## 下载

${hasDesktop ? `**[Windows 桌面版安装包（x64）](${desktop}-Setup.exe)** · [应用内更新包](${desktop}.ppm) · [安装与迁移指南](https://github.com/${repo}/blob/${metadata.tag}/desktop/windows/m7/README.md)

首次安装、升级或修复请选安装包。需要 Windows 10/11 和 .NET Framework 4.8。安装器未使用 Authenticode 签名，Windows 可能提示未知发布者。\n` : ''}
| 浏览器管理 | 下载 |
| --- | --- |
${rows.join('\n')}

便携包内置 Node.js 和 Mihomo ${manifest.version}。升级前请保留原解压目录中的 \`data\` 文件夹。

## 本版变化

${metadata.notes}

## 完整性校验

请对照 [SHA256SUMS.txt](${download}/SHA256SUMS.txt) 检查下载文件。Windows 可运行 \`Get-FileHash -Algorithm SHA256 <文件>\`。便携包内含 \`sbom.cdx.json\` 和 \`app/build-info.json\`，可用 \`gh attestation verify <便携包> --repo ${repo}\` 验证构建来源。

## 容器镜像

${process.env.RELEASE_IMAGE_DIGEST ? `Linux amd64/arm64：\`${process.env.RELEASE_IMAGE}:${metadata.tag}\`。建议固定不可变摘要：\`${process.env.RELEASE_IMAGE}@${process.env.RELEASE_IMAGE_DIGEST}\`。镜像附带 BuildKit SBOM 和来源证明。` : '本次 Draft 验证没有推送 GHCR 镜像；正式发布后才会提供镜像摘要。'}
`
  const outputFile = path.resolve(output)
  await mkdir(path.dirname(outputFile), { recursive: true })
  await writeFile(outputFile, content, 'utf8')
  console.log(`发行说明已生成：${outputFile}`)
}

main().catch(error => { console.error(error.message); process.exitCode = 1 })
