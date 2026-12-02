# 项目协作约定

- Mac 与 Windows 共用源码。主程序位于 `src/LazyCat`，Office 渲染器位于 `src/LazyCat.OfficeRenderer`。
- 阅读和显示调整保持源文档只读。新增格式复用现有会话、取消、资源预算和缓存接口。
- 使用 .NET 10 SDK 执行 Release 构建及受影响的检查，记录实际验证的平台和结果。
- 构建产物、私人测试素材、日志和本机用户数据留在 Git 已忽略的位置。保留第三方版权及许可说明。
