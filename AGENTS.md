# 项目协作约定

- **【最高优先级铁律】全平台 OpenAPI 契约优先**：凡涉及与鹰锤NAS 服务端或跨端 HTTP 接口交互的功能，必须优先严格遵守 `../YingChuiNAS/docs/OpenAPI_设计规范.md`，以 `../YingChuiNAS/docs/openapi.json` 作为唯一接口与数据模型真源，禁止私自约定未入契约的隐藏接口或字段。
- 所有前端设计、审查与改进以 Impeccable 为主技能。入口：`/Users/chongyang/.codex/skills/impeccable/SKILL.md`。用户已明确将本项目从 UI UX Pro Max 切换到 Impeccable。
- 登录后账户页按用户后续要求试用 Taste Skill 的 `minimalist-ui`（`/Users/chongyang/.codex/skills/minimalist-skill/SKILL.md`），优先紧凑、平面、轻量控件。`high-end-visual-design` 中的大胶囊、嵌套卡片和夸张留白与用户要求冲突，不套用。
- 先检查现有界面与真实状态，按任务选择精简、布局、交互或审查流程；保持 macOS / iPadOS 原生控件与习惯，不能照搬网页组件。
- 用户已授权自主完成设计、开发、编译和调试。已确定的需求不重复确认；真正缺少产品信息时再询问。
- 登录与其他账户功能必须同时更新 Mac 和 iPad，共享账户组件优先。保留底部 Apple 图标入口与“取消”。
- 界面极简，不添加摘要、小标题、路径或无必要说明；保留必要错误与恢复操作。
- 优先复用通用组件，复杂功能分模块，避免上帝文件。
- 禁止使用 Git、环境变量或 seed 数据回退。没有数据明确报错，不能跳过错误继续。
- 不请求截图权限；可使用应用自身的离屏渲染验证布局。
- 代码日志使用中文，不使用表情；bat 文件不得包含中文。
- 必须由用户手动完成的操作，在交付时明确说明。
