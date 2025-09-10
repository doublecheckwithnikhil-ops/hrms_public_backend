using System;
using HRMSAPI.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace HRMSAPI.Services
{
    public class PermissionNotificationService : IPermissionNotificationService
    {
        private readonly IHubContext<PermissionHub> _hubContext;

        public PermissionNotificationService(IHubContext<PermissionHub> hubContext)
        {
            _hubContext = hubContext;
        }

        public async Task NotifyPermissionChangeAsync(int roleId, string changeType)
        {
            // Notify all users with this role
            await _hubContext.Clients.Group($"Role_{roleId}").SendAsync("PermissionChanged", new
            {
                RoleId = roleId,
                ChangeType = changeType,
                Timestamp = DateTime.UtcNow
            });
        }

        public async Task NotifyUserPermissionChangeAsync(int userId, int roleId, string changeType)
        {
            // Notify specific user
            await _hubContext.Clients.Group($"User_{userId}").SendAsync("UserPermissionChanged", new
            {
                UserId = userId,
                RoleId = roleId,
                ChangeType = changeType,
                Timestamp = DateTime.UtcNow
            });
        }

        public async Task NotifyAllUsersAsync(string changeType)
        {
            // Notify all connected users
            await _hubContext.Clients.All.SendAsync("GlobalPermissionChanged", new
            {
                ChangeType = changeType,
                Timestamp = DateTime.UtcNow
            });
        }
    }
} 