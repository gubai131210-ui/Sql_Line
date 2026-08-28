using System;
using System.Threading;
using System.Threading.Tasks;
using MESApiSource;
using Sql_Line.Helpers;
using Sql_Line.Models;

namespace Sql_Line.Services
{
    /// <summary>
    /// 从 MES 拉取 CaseSN 与 tongxin difference1～12。
    /// </summary>
    public sealed class MesTongxinDifferenceService
    {
        private readonly ImesFunction _mes;
        private readonly AppOptions _options;

        public MesTongxinDifferenceService(ImesFunction mes, AppOptions options)
        {
            _mes = mes ?? throw new ArgumentNullException(nameof(mes));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public async Task<string> ResolveCaseSnAsync(string plcSn, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(plcSn))
            {
                return null;
            }

            var result = await _mes.GetSnInfo(plcSn.Trim()).ConfigureAwait(false);
            if (!result.Result || !(result.obj is SN_Info info))
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(info.CaseSN) ? null : info.CaseSN.Trim();
        }

        public async Task<MesTongxinFetchResult> FetchAsync(string caseSn, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = new MesTongxinFetchResult();
            if (string.IsNullOrWhiteSpace(caseSn))
            {
                output.ErrorMessage = "CaseSN 为空";
                return output;
            }

            var snInfoResult = await _mes.GetSnInfo(caseSn.Trim()).ConfigureAwait(false);
            if (!snInfoResult.Result || !(snInfoResult.obj is SN_Info snInfo))
            {
                output.ErrorMessage = snInfoResult.FailDescription ?? "GetSnInfo(CaseSN) 失败";
                return output;
            }

            output.SnInfo = snInfo;
            var wipGroup = _options.MesTongxinWipGroup;
            var prefix = _options.MesTongxinItemPrefix ?? "tongxin difference";
            var okCount = 0;
            var failCount = 0;

            for (var i = 1; i <= 12; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var itemName = prefix + i;
                var query = await _mes.TestValueQueryWithFixedGroup(snInfo, itemName, itemName, wipGroup)
                    .ConfigureAwait(false);
                var value = MesTestValueParser.ParseFirstValue(query);
                output.Values[i - 1] = value;
                if (value.HasValue)
                {
                    okCount++;
                }
                else
                {
                    failCount++;
                }
            }

            output.OkCount = okCount;
            output.FailCount = failCount;
            output.Status = MesSyncStatusHelper.Resolve(okCount, failCount);
            return output;
        }

        /// <summary>PLC SN → CaseSN → 12 点同心差。</summary>
        public async Task<MesTongxinFetchResult> FetchForPlcSnAsync(string plcSn, CancellationToken cancellationToken)
        {
            var result = new MesTongxinFetchResult();
            var caseSn = await ResolveCaseSnAsync(plcSn, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(caseSn))
            {
                result.ErrorMessage = "无法从 MES 解析 CaseSN";
                return result;
            }

            result.CaseSN = caseSn;
            var fetched = await FetchAsync(caseSn, cancellationToken).ConfigureAwait(false);
            result.CaseSN = caseSn;
            result.SnInfo = fetched.SnInfo;
            result.Values = fetched.Values;
            result.OkCount = fetched.OkCount;
            result.FailCount = fetched.FailCount;
            result.Status = fetched.Status;
            result.ErrorMessage = fetched.ErrorMessage;
            return result;
        }
    }

    public sealed class MesTongxinFetchResult
    {
        public string CaseSN { get; set; }
        public SN_Info SnInfo { get; set; }
        public decimal?[] Values { get; set; } = new decimal?[12];
        public int OkCount { get; set; }
        public int FailCount { get; set; }
        public MesSyncStatus Status { get; set; } = MesSyncStatus.Failed;
        public string ErrorMessage { get; set; }
    }
}
