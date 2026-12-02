using LazyCat.Core;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using static MetadataExtractor.Formats.Exif.ExifDirectoryBase;

namespace LazyCat.Services;

internal static class ExifDisplay
{
    internal static ExifEntry? Read(ExifDirectoryBase directory, Tag tag)
    {
        var value = tag.Description;
        if (string.IsNullOrWhiteSpace(value)) return null;
        var label = (directory switch
        {
            GpsDirectory => GpsLabel(tag.Type),
            ExifInteropDirectory => InteropLabel(tag.Type),
            _ => ImageLabel(tag.Type)
        }) ?? $"字段 0x{tag.Type:X4}（{tag.Name}）";
        if (directory is ExifThumbnailDirectory) label = "缩略图 · " + label;

        if (directory is not (GpsDirectory or ExifInteropDirectory) && directory.TryGetInt32(tag.Type, out var number))
            value = (tag.Type, number) switch
            {
                (TagImageWidth or TagImageHeight or TagExifImageWidth or TagExifImageHeight, > 0) => $"{number} 像素",
                (TagResolutionUnit, 1) => "无单位",
                (TagResolutionUnit, 2) => "英寸",
                (TagResolutionUnit, 3) => "厘米",
                (TagWhiteBalanceMode, 0) => "自动",
                (TagWhiteBalanceMode, 1) => "手动",
                (TagExposureMode, 0) => "自动曝光",
                (TagExposureMode, 1) => "手动曝光",
                (TagExposureMode, 2) => "自动包围曝光",
                (TagOrientation, 1) => "正常",
                (TagOrientation, 2) => "水平镜像",
                (TagOrientation, 3) => "旋转 180°",
                (TagOrientation, 4) => "垂直镜像",
                (TagOrientation, 5) => "转置",
                (TagOrientation, 6) => "顺时针旋转 90°",
                (TagOrientation, 7) => "反向转置",
                (TagOrientation, 8) => "逆时针旋转 90°",
                _ => value
            };
        return new(label, value);
    }

    private static string? ImageLabel(int tag) => tag switch
    {
        TagImageWidth or TagExifImageWidth => "图像宽度",
        TagImageHeight or TagExifImageHeight => "图像高度",
        TagBitsPerSample => "每通道位深",
        TagCompression => "压缩方式",
        TagPhotometricInterpretation => "光度解释",
        TagDocumentName => "文档名称",
        TagImageDescription => "图像描述",
        TagMake => "相机厂商",
        TagModel => "相机型号",
        TagOrientation => "图像方向",
        TagSamplesPerPixel => "每像素采样数",
        TagXResolution => "水平分辨率",
        TagYResolution => "垂直分辨率",
        TagPlanarConfiguration => "像素存储方式",
        TagResolutionUnit => "分辨率单位",
        TagSoftware => "软件",
        TagDateTime => "图像修改时间",
        TagArtist or TagWinAuthor => "作者",
        TagCopyright => "版权",
        TagExposureTime => "曝光时间",
        TagFNumber => "光圈值",
        TagExposureProgram => "曝光程序",
        TagIsoEquivalent or TagIsoSpeed => "ISO 感光度",
        TagSensitivityType => "感光度类型",
        TagExifVersion => "EXIF 版本",
        TagDateTimeOriginal => "拍摄时间",
        TagDateTimeDigitized => "数字化时间",
        TagTimeZone => "修改时区",
        TagTimeZoneOriginal => "拍摄时区",
        TagTimeZoneDigitized => "数字化时区",
        TagComponentsConfiguration => "分量配置",
        TagCompressedAverageBitsPerPixel => "压缩后每像素平均位数",
        TagShutterSpeed => "快门速度",
        TagAperture => "光圈",
        TagBrightnessValue => "亮度值",
        TagExposureBias => "曝光补偿",
        TagMaxAperture => "最大光圈",
        TagSubjectDistance => "物距",
        TagMeteringMode => "测光模式",
        TagWhiteBalance => "光源",
        TagFlash => "闪光灯",
        TagFocalLength => "焦距",
        TagMakernote => "厂商备注",
        TagUserComment or TagWinComment => "备注",
        TagSubsecondTime => "修改时间小数秒",
        TagSubsecondTimeOriginal => "拍摄时间小数秒",
        TagSubsecondTimeDigitized => "数字化时间小数秒",
        TagWinTitle => "标题",
        TagWinKeywords => "关键词",
        TagWinSubject => "主题",
        TagFlashpixVersion => "FlashPix 版本",
        TagColorSpace => "色彩空间",
        TagFocalPlaneXResolution => "焦平面水平分辨率",
        TagFocalPlaneYResolution => "焦平面垂直分辨率",
        TagFocalPlaneResolutionUnit => "焦平面分辨率单位",
        TagSensingMethod => "感光方式",
        TagFileSource => "图像来源",
        TagSceneType => "场景类型",
        TagCustomRendered => "图像处理方式",
        TagExposureMode => "曝光模式",
        TagWhiteBalanceMode => "白平衡模式",
        TagDigitalZoomRatio => "数码变焦倍率",
        Tag35MMFilmEquivFocalLength => "35 mm 等效焦距",
        TagSceneCaptureType => "拍摄场景",
        TagContrast => "对比度",
        TagSaturation => "饱和度",
        TagSharpness => "锐度",
        TagSubjectDistanceRange => "物距范围",
        TagImageUniqueId => "图像唯一标识",
        TagCameraOwnerName => "相机所有者",
        TagBodySerialNumber => "机身序列号",
        TagLensSpecification => "镜头规格",
        TagLensMake => "镜头厂商",
        TagLensModel or TagLens => "镜头型号",
        TagLensSerialNumber => "镜头序列号",
        _ => null
    };

    private static string? GpsLabel(int tag) => tag switch
    {
        GpsDirectory.TagVersionId => "GPS 版本",
        GpsDirectory.TagLatitudeRef => "纬度方向",
        GpsDirectory.TagLatitude => "纬度",
        GpsDirectory.TagLongitudeRef => "经度方向",
        GpsDirectory.TagLongitude => "经度",
        GpsDirectory.TagAltitudeRef => "海拔基准",
        GpsDirectory.TagAltitude => "海拔",
        GpsDirectory.TagTimeStamp => "GPS 时间",
        GpsDirectory.TagSatellites => "定位卫星",
        GpsDirectory.TagStatus => "定位状态",
        GpsDirectory.TagMeasureMode => "定位模式",
        GpsDirectory.TagDop => "定位精度因子",
        GpsDirectory.TagSpeedRef => "速度单位",
        GpsDirectory.TagSpeed => "速度",
        GpsDirectory.TagTrackRef => "航迹方向基准",
        GpsDirectory.TagTrack => "航迹方向",
        GpsDirectory.TagImgDirectionRef => "拍摄方向基准",
        GpsDirectory.TagImgDirection => "拍摄方向",
        GpsDirectory.TagMapDatum => "坐标基准",
        GpsDirectory.TagDestLatitudeRef => "目标纬度方向",
        GpsDirectory.TagDestLatitude => "目标纬度",
        GpsDirectory.TagDestLongitudeRef => "目标经度方向",
        GpsDirectory.TagDestLongitude => "目标经度",
        GpsDirectory.TagDestBearingRef => "目标方位基准",
        GpsDirectory.TagDestBearing => "目标方位",
        GpsDirectory.TagDestDistanceRef => "目标距离单位",
        GpsDirectory.TagDestDistance => "目标距离",
        GpsDirectory.TagProcessingMethod => "定位处理方式",
        GpsDirectory.TagAreaInformation => "区域信息",
        GpsDirectory.TagDateStamp => "GPS 日期",
        GpsDirectory.TagDifferential => "差分校正",
        GpsDirectory.TagHPositioningError => "水平定位误差",
        _ => null
    };

    private static string? InteropLabel(int tag) => tag switch
    {
        TagInteropIndex => "互操作标识",
        TagInteropVersion => "互操作版本",
        TagRelatedImageFileFormat => "关联图像格式",
        TagRelatedImageWidth => "关联图像宽度",
        TagRelatedImageHeight => "关联图像高度",
        _ => null
    };
}
