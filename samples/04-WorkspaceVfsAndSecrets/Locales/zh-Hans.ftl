ext-name = 04 Workspace VFS & Secrets
ext-description = 虚拟文件系统提供者、工作区挂载生命周期与受系统认证保护的凭据保险库示例。

fs-memvault = 内存保险库
secret-api-token = 服务 API 令牌

cmd-mount-vault = Workspace VFS: 挂载内存保险库
cmd-unmount-vault = Workspace VFS: 卸载内存保险库
cmd-configure-api-token = Secrets: 配置 API 令牌
cmd-verify-api-token = Secrets: 验证 API 令牌
cmd-delete-api-token = Secrets: 删除 API 令牌

vfs-title = 内存保险库
vfs-mounted = 已将 { $source } 挂载到 { $path }。
vfs-already-mounted = 已挂载于 { $path }。
vfs-rejected = 挂载被拒绝：{ $reason }
vfs-unmounted = 已卸载 { $path }。

secrets-title = 凭据保险库
secret-prompt-title = 配置服务 API 令牌
secret-prompt-description = 输入令牌以使用操作系统用户验证加密保存。
secret-stored = 令牌已安全保存。
secret-canceled = 已取消令牌配置。
secret-auth-failed = 认证失败：{ $reason }
secret-vault-unavailable = 保险库不可用：{ $reason }
secret-access-denied = 访问被拒绝：{ $reason }
secret-not-found = 尚未配置令牌。
secret-unlocked-valid = 已解锁有效令牌（{ $length } 字符）。
secret-unlocked-invalid = 已解锁令牌（{ $length } 字符），但包含异常空白或控制字符。
secret-delete-confirm-title = 删除 API 令牌
secret-delete-confirm-body = 确定从保险库永久删除已保存的 API 令牌吗？
secret-delete-confirm-ok = 删除
secret-deleted = 已删除 API 令牌。
