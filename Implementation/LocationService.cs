using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Roomsy.DTOS.GenericsResponses;
using System.Net;

namespace HRMSAPI.Implementation
{
    public class LocationService: BaseService,ILocationService
    {
        private readonly IConfiguration _configuration;
        private readonly HRMSContext _context;
        private readonly ILogger<LocationService> _logger;

        public LocationService(HRMSContext context, IConfiguration configuration, ILogger<LocationService> logger) : base(context)
        {
            _configuration = configuration;
            _context = context;
            _logger = logger;
        }

        public async Task<FetchAndResponse> UploadLocationsExcelAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "LOC CODE", "LOCATION", "ZONE", "REGION", "CLUSTER", "STATE", "STATUS" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Bulk fetch all existing data
                var zones = await _context.tblZones.ToListAsync();
                var clusters = await _context.Clusters.ToListAsync();
                var regions = await _context.tblRegions.ToListAsync();
                var states = await _context.tblStates.ToListAsync();
                var locations = await _context.tblLocations.ToListAsync();

                // 2. Prepare in-memory dictionaries for fast lookup
                var zoneDict = zones.ToDictionary(z => z.ZoneName, z => z);
                var clusterDict = clusters.ToDictionary(c => c.ClusterName, c => c);
                var regionDict = regions.ToDictionary(r => r.RegionName, r => r);
                var stateDict = states.ToDictionary(s => s.StateName, s => s);
                var locationDict = locations.ToDictionary(l => (l.LocationName, l.STCode), l => l);

                // 3. Track new entities to add
                var newZones = new List<tblZone>();
                var newClusters = new List<Cluster>();
                var newRegions = new List<tblRegion>();
                var newStates = new List<tblState>();
                var newLocations = new List<tblLocation>();
                var updatedLocations = new List<tblLocation>();

                // Track STCodes seen in this Excel to catch duplicates
                var seenStCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var row in rows)
                {
                    var locCode = row.Cell(1).GetValue<string>()?.Trim();
                    var locationName = row.Cell(2).GetValue<string>()?.Trim();
                    var zoneName = row.Cell(3).GetValue<string>()?.Trim();
                    var regionName = row.Cell(4).GetValue<string>()?.Trim();
                    var clusterName = row.Cell(5).GetValue<string>()?.Trim();
                    var stateName = row.Cell(6).GetValue<string>()?.Trim();
                    var status = row.Cell(7).GetValue<string>()?.Trim();

                    int? zoneId = null, clusterId = null, regionId = null, stateId = null;

                    // Check for duplicate STCode in Excel
                    if (!string.IsNullOrEmpty(locCode))
                    {
                        if (!seenStCodes.Add(locCode))
                        {
                            return BuildFetchErrorResponse($"Duplicate STCode '{locCode}' found in Excel.", HttpStatusCode.BadRequest);
                        }
                    }

                    // Zone
                    tblZone zone = null;
                    if (!string.IsNullOrEmpty(zoneName))
                    {
                        if (!zoneDict.TryGetValue(zoneName, out zone))
                        {
                            zone = new tblZone { ZoneName = zoneName, IsActive = true, CreatedOn = DateTime.UtcNow };
                            newZones.Add(zone);
                            zoneDict[zoneName] = zone;
                        }
                        zoneId = zone.Id;
                    }

                    // Cluster
                    Cluster cluster = null;
                    if (!string.IsNullOrEmpty(clusterName))
                    {
                        if (!clusterDict.TryGetValue(clusterName, out cluster))
                        {
                            cluster = new Cluster { ClusterName = clusterName, IsActive = true, CreatedOn = DateTime.UtcNow };
                            newClusters.Add(cluster);
                            clusterDict[clusterName] = cluster;
                        }
                        clusterId = cluster.Id;
                    }

                    // Region
                    tblRegion region = null;
                    if (!string.IsNullOrEmpty(regionName))
                    {
                        if (!regionDict.TryGetValue(regionName, out region))
                        {
                            region = new tblRegion { RegionName = regionName, CreatedOn = DateTime.UtcNow };
                            newRegions.Add(region);
                            regionDict[regionName] = region;
                        }
                        regionId = region.RegionId;
                    }

                    // State
                    tblState state = null;
                    if (!string.IsNullOrEmpty(stateName))
                    {
                        if (!stateDict.TryGetValue(stateName, out state))
                        {
                            state = new tblState { StateName = stateName, RegionId = Convert.ToInt32(regionId), CreatedOn = DateTime.UtcNow };
                            newStates.Add(state);
                            stateDict[stateName] = state;
                        }
                        else if (regionId.HasValue && state.RegionId != regionId)
                        {
                            state.RegionId = Convert.ToInt32(regionId);
                        }
                        stateId = state.StateId;
                    }

                    // Location: Check by STCode only
                    tblLocation location = null;
                    if (!string.IsNullOrEmpty(locCode))
                    {
                        location = await _context.tblLocations.FirstOrDefaultAsync(l => l.STCode == locCode);
                        if (location == null)
                        {
                            location = new tblLocation
                            {
                                LocationName = locationName,
                                STCode = locCode,
                                ZoneId = zoneId,
                                ClusterId = clusterId,
                                RegionId = regionId,
                                StateId = stateId,
                                IsActive = status?.ToLower() == "active",
                                CreatedOn = DateTime.UtcNow
                            };
                            newLocations.Add(location);
                            locationDict[(locationName, locCode)] = location;
                        }
                        else
                        {
                            // Update existing location
                            location.LocationName = locationName; // Optionally update name
                            location.ZoneId = zoneId;
                            location.ClusterId = clusterId;
                            location.RegionId = regionId;
                            location.StateId = stateId;
                            location.IsActive = status?.ToLower() == "active";
                            updatedLocations.Add(location);
                        }
                    }
                }

                // 4. Bulk insert new entities
                if (newZones.Any()) _context.tblZones.AddRange(newZones);
                if (newClusters.Any()) _context.Clusters.AddRange(newClusters);
                if (newRegions.Any()) _context.tblRegions.AddRange(newRegions);
                if (newStates.Any()) _context.tblStates.AddRange(newStates);

                await _context.SaveChangesAsync();

                // Now that new entities have IDs, update foreign keys for new locations
                foreach (var loc in newLocations)
                {
                    if (!string.IsNullOrEmpty(loc.ZoneId?.ToString()))
                        loc.ZoneId = zoneDict.Values.FirstOrDefault(z => z.ZoneName == zones.FirstOrDefault(zz => zz.Id == loc.ZoneId)?.ZoneName)?.Id;
                    if (!string.IsNullOrEmpty(loc.ClusterId?.ToString()))
                        loc.ClusterId = clusterDict.Values.FirstOrDefault(c => c.ClusterName == clusters.FirstOrDefault(cc => cc.Id == loc.ClusterId)?.ClusterName)?.Id;
                    if (!string.IsNullOrEmpty(loc.RegionId?.ToString()))
                        loc.RegionId = regionDict.Values.FirstOrDefault(r => r.RegionName == regions.FirstOrDefault(rr => rr.RegionId == loc.RegionId)?.RegionName)?.RegionId;
                    if (!string.IsNullOrEmpty(loc.StateId?.ToString()))
                        loc.StateId = stateDict.Values.FirstOrDefault(s => s.StateName == states.FirstOrDefault(ss => ss.StateId == loc.StateId)?.StateName)?.StateId;
                }

                if (newLocations.Any()) _context.tblLocations.AddRange(newLocations);
                if (updatedLocations.Any()) _context.tblLocations.UpdateRange(updatedLocations);

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return BuildFetchSuccessResponse("Locations uploaded successfully", null);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                return BuildFetchErrorResponse($"Error uploading locations: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }

        public async Task<FetchAndResponse> getAllLocation()
        {
            try {
                var res = _context.LocationMasters.AsNoTracking().AsQueryable().ToList();
                if (res == null || res.Count < 1)
                    return BuildFetchErrorResponse("No Data Found",HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Data Fetched",res);
            }
            catch (Exception ex) {
                return BuildFetchErrorResponse(ex.Message,HttpStatusCode.BadRequest);
            }
        }
    }
}