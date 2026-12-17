import { recordAudit } from '../audit/record.mjs'
import { apiError } from '../http/responses.mjs'
import { deviceError } from '../devices/adb.mjs'

export function registerDeviceRoutes(app, { service, auditStore, mutationGate }) {
  const handle = (operation, action) => async (req, res) => {
    try {
      const result = await operation(req)
      if (action) {
        const pendingMessage = action === 'device.connect' ? '已安排恢复原设置后重新接入' : '已停止自动接入，等待恢复原代理设置'
        recordAudit(auditStore, req, { action, targetType: 'device', targetId: req.params.id, message: result.pending ? pendingMessage : '设备代理操作完成' })
      }
      res.set('Cache-Control', 'no-store').json(result)
    } catch (error) {
      if (action) recordAudit(auditStore, req, { action, outcome: 'failure', targetType: 'device', targetId: req.params.id, message: error.message })
      apiError(req, res, { status: error.status || 502, code: error.code || 'DEVICE_OPERATION_FAILED', message: error.message, error })
    }
  }
  const id = req => {
    if (!/^[0-9a-f]{24}$/.test(req.params.id)) throw deviceError('设备标识无效，请刷新后重试。', 'INVALID_DEVICE_ID', 400)
    return req.params.id
  }
  app.get('/api/devices', handle(() => service.snapshot()))
  app.post('/api/devices/:id/connect', mutationGate.mutation(handle(req => service.connect(id(req), req.body?.port, req.body?.mode), 'device.connect')))
  app.post('/api/devices/:id/disconnect', mutationGate.mutation(handle(req => service.disconnect(id(req)), 'device.disconnect')))
  app.post('/api/devices/:id/verify', mutationGate.mutation(handle(req => service.verify(id(req)), 'device.verify')))
  app.post('/api/devices/:id/diagnose', mutationGate.mutation(handle(req =>
    service.diagnose(id(req), req.body?.port, req.body?.mode), 'device.diagnose')))
}
