#include <osg/Geode>
#include <osg/Geometry>
#include <osg/NodeVisitor>
#include <osg/PagedLOD>
#include <osg/PrimitiveSet>
#include <osg/BoundingSphere>
#include <osg/Array>
#include <osg/Version>
#include <osgDB/ReadFile>
#include <osgDB/Registry>
#include <gdal_priv.h>
#include <ogr_spatialref.h>
#include <charconv>
#include <cctype>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <functional>
#include <iomanip>
#include <iostream>
#include <algorithm>
#include <limits>
#include <locale>
#include <map>
#include <memory>
#include <regex>
#include <set>
#include <sstream>
#include <string>
#include <system_error>
#include <vector>
#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#endif
namespace fs = std::filesystem;

struct Metadata {
    fs::path path;
    std::string srs;
    osg::Vec3d origin;
};

enum class LandCoverPointStatus { Keep, OutsideImage, ClassExcluded };

static bool isRegularFile(const fs::path& path) {
    std::error_code ec;
    return fs::is_regular_file(path,ec)&&!ec;
}

static bool isDirectory(const fs::path& path) {
    std::error_code ec;
    return fs::is_directory(path,ec)&&!ec;
}

static bool readMetadata(const fs::path& inputPath,Metadata& metadata,std::string& error,bool& missing) {
    missing=false;
    std::vector<fs::path> candidates;
    if(isRegularFile(inputPath)) {
        fs::path directory=inputPath.parent_path();
        while(!directory.empty()) {
            const fs::path candidate=directory/"metadata.xml";
            std::error_code statusError;
            if(fs::is_regular_file(candidate,statusError)&&!statusError) {
                candidates.push_back(candidate);
                break;
            }
            const fs::path parent=directory.parent_path();
            if(parent==directory) break;
            directory=parent;
        }
    } else {
        std::error_code scanError;
        fs::recursive_directory_iterator iterator(inputPath,
            fs::directory_options::skip_permission_denied,scanError);
        if(scanError) {
            error="cannot scan input folder: "+scanError.message();
            return false;
        }
        const fs::recursive_directory_iterator end;
        while(iterator!=end) {
            const auto& entry=*iterator;
            std::error_code entryError;
            if(entry.is_regular_file(entryError)&&!entryError&&
               entry.path().filename()=="metadata.xml")
                candidates.push_back(entry.path());
            iterator.increment(scanError);
            if(scanError) {
                error="cannot scan input folder: "+scanError.message();
                return false;
            }
        }
    }
    if(candidates.empty()) {
        error="metadata.xml not found";
        missing=true;
        return false;
    }
    const fs::path root=isRegularFile(inputPath)?inputPath.parent_path():inputPath;
    std::sort(candidates.begin(),candidates.end(),[&](const fs::path& a,const fs::path& b) {
        std::error_code errorA,errorB;
        fs::path relativeA=fs::relative(a,root,errorA);
        fs::path relativeB=fs::relative(b,root,errorB);
        if(errorA) relativeA=a;
        if(errorB) relativeB=b;
        const auto nativeA=relativeA.native();
        const auto nativeB=relativeB.native();
        return nativeA.size()==nativeB.size()?nativeA<nativeB:nativeA.size()<nativeB.size();
    });
    metadata.path=candidates.front();
    std::ifstream input(metadata.path);
    if(!input) {
        error="cannot open "+metadata.path.string();
        return false;
    }
    const std::string xml((std::istreambuf_iterator<char>(input)),std::istreambuf_iterator<char>());
    std::smatch match;
    if(!std::regex_search(xml,match,std::regex(R"(<SRS>\s*([^<]+)\s*</SRS>)"))) {
        error="SRS element missing in "+metadata.path.string();
        return false;
    }
    metadata.srs=match[1].str();
    const auto first=metadata.srs.find_first_not_of(" \t\r\n");
    const auto last=metadata.srs.find_last_not_of(" \t\r\n");
    if(first==std::string::npos) {
        error="SRS element is empty in "+metadata.path.string();
        return false;
    }
    metadata.srs=metadata.srs.substr(first,last-first+1);
    if(!std::regex_search(xml,match,std::regex(R"(<SRSOrigin>\s*([^<]+)\s*</SRSOrigin>)"))) {
        error="SRSOrigin element missing in "+metadata.path.string();
        return false;
    }
    std::istringstream values(match[1].str());
    values.imbue(std::locale::classic());
    double x=0,y=0,z=0;
    char firstComma=0,secondComma=0;
    if(!(values>>x>>firstComma>>y>>secondComma>>z)||firstComma!=','||secondComma!=',') {
        error="invalid SRSOrigin in "+metadata.path.string();
        return false;
    }
    values>>std::ws;
    if(!values.eof()||!std::isfinite(x)||!std::isfinite(y)||!std::isfinite(z)) {
        error="invalid SRSOrigin in "+metadata.path.string();
        return false;
    }
    metadata.origin.set(x,y,z);
    return true;
}

static bool getLod(const std::string& name,int& lod) {
    std::size_t marker=0;
    while((marker=name.find("_L",marker))!=std::string::npos) {
        const auto begin=marker+2;
        const auto end=name.find('_',begin);
        if(end!=std::string::npos&&end!=begin) {
            int candidate=0;
            const auto result=std::from_chars(name.data()+begin,name.data()+end,candidate);
            if(result.ec==std::errc{}&&result.ptr==name.data()+end&&candidate>=0&&candidate<=24) {
                lod=candidate;
                return true;
            }
        }
        marker+=2;
    }
    return false;
}

class LandCoverMask {
public:
    bool load(const fs::path& path,const std::string& modelSrs,
              const fs::path& manualRegionsPath,std::string& error) {
        CPLSetConfigOption("GTIFF_SRS_SOURCE","EPSG");
        GDALAllRegister();
        auto* rawDataset=static_cast<GDALDataset*>(GDALOpen(path.u8string().c_str(),GA_ReadOnly));
        if(!rawDataset) {
            error="cannot open image: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
        std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> dataset(rawDataset,[](GDALDataset* p){GDALClose(p);});
        const int sourceBands=dataset->GetRasterCount();
        if(sourceBands<1) {
            error="image must contain at least one raster band";
            return false;
        }
        const bool hasRgb=sourceBands>=3;
        const auto* imageSrs=dataset->GetSpatialRef();
        OGRSpatialReference expectedSrs;
        expectedSrs.SetAxisMappingStrategy(OAMS_TRADITIONAL_GIS_ORDER);
        if(!imageSrs||expectedSrs.SetFromUserInput(modelSrs.c_str())!=OGRERR_NONE) {
            error="image or model coordinate reference system is missing or invalid";
            return false;
        }
        OGRSpatialReference normalizedImageSrs(*imageSrs);
        normalizedImageSrs.SetAxisMappingStrategy(OAMS_TRADITIONAL_GIS_ORDER);
        if(!expectedSrs.IsSame(&normalizedImageSrs)) {
            error="image coordinate reference system does not match the OSGB model";
            return false;
        }
        double transform[6];
        if(dataset->GetGeoTransform(transform)!=CE_None||!GDALInvGeoTransform(transform,inverseTransform_)) {
            error="image has no usable georeferencing transform";
            return false;
        }
        std::copy(transform,transform+6,transform_);
        rasterWidth_=dataset->GetRasterXSize();
        rasterHeight_=dataset->GetRasterYSize();
        if(rasterWidth_<=0||rasterHeight_<=0) {
            error="image dimensions are invalid";
            return false;
        }
        width_=(rasterWidth_+3)/4;
        height_=(rasterHeight_+3)/4;
        if(!manualRegionsPath.empty()&&!loadManualRegions(manualRegionsPath,error)) return false;
        const int alphaBand=hasRgb
            ?sourceBands>=4&&dataset->GetRasterBand(4)->GetColorInterpretation()==GCI_AlphaBand?4:0
            :sourceBands>=2&&dataset->GetRasterBand(2)->GetColorInterpretation()==GCI_AlphaBand?2:0;
        const bool hasAlpha=alphaBand>0;
        const int channels=hasAlpha?4:3;
        std::vector<std::uint8_t> pixels(static_cast<std::size_t>(width_)*height_*channels);
        int bands[4]={1,hasRgb?2:1,hasRgb?3:1,alphaBand};
        GDALRasterIOExtraArg extra;
        INIT_RASTERIO_EXTRA_ARG(extra);
        extra.eResampleAlg=GRIORA_Average;
        if(dataset->RasterIO(GF_Read,0,0,rasterWidth_,rasterHeight_,pixels.data(),width_,height_,
                             GDT_Byte,channels,bands,channels,
                             static_cast<GSpacing>(width_)*channels,1,&extra)!=CE_None) {
            error="cannot read image pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
        std::vector<std::uint8_t> dataMask(static_cast<std::size_t>(width_)*height_,255);
        GDALRasterBand* sourceMask=dataset->GetRasterBand(1)->GetMaskBand();
        if(sourceMask&&(sourceMask->GetMaskFlags()&GMF_ALL_VALID)==0&&
           sourceMask->RasterIO(GF_Read,0,0,rasterWidth_,rasterHeight_,dataMask.data(),
                               width_,height_,GDT_Byte,0,0,&extra)!=CE_None) {
            error="cannot read image validity mask: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
        mask_.resize(static_cast<std::size_t>(width_)*height_);
        coverage_.resize(mask_.size());
        for(std::size_t i=0;i<mask_.size();++i) {
            const auto offset=i*channels;
            const int red=pixels[offset];
            const int green=pixels[offset+1];
            const int blue=pixels[offset+2];
            const int brightness=(red+green+blue)/3;
            const int chroma=std::max({red,green,blue})-std::min({red,green,blue});
            const bool transparent=dataMask[i]<32||(hasAlpha&&pixels[offset+3]<32);
            const bool vegetation=green>45&&green-red>8&&green-blue>5;
            const bool blueRoof=blue>65&&blue-red>18&&blue-green>8&&blue*100>red*118;
            const bool redRoof=red>95&&red-green>30&&red-blue>35&&red*100>green*130;
            const bool darkNeutralRoof=chroma<18&&brightness<90;
            coverage_[i]=static_cast<std::uint8_t>(!transparent);
            mask_[i]=static_cast<std::uint8_t>(!transparent&&(!hasRgb||
                (!vegetation&&!blueRoof&&!redRoof&&!darkNeutralRoof)));
        }
        if(!manualRegionsWorld_.empty()) {
            selectionMinX_=selectionMinY_=std::numeric_limits<double>::infinity();
            selectionMaxX_=selectionMaxY_=-std::numeric_limits<double>::infinity();
            for(const auto& polygon:manualRegionsWorld_)
                for(const auto& point:polygon) {
                    selectionMinX_=std::min(selectionMinX_,point.first);
                    selectionMinY_=std::min(selectionMinY_,point.second);
                    selectionMaxX_=std::max(selectionMaxX_,point.first);
                    selectionMaxY_=std::max(selectionMaxY_,point.second);
                }
            hasSelectionBounds_=std::isfinite(selectionMinX_)&&std::isfinite(selectionMinY_)&&
                std::isfinite(selectionMaxX_)&&std::isfinite(selectionMaxY_);
        } else {
            const double corners[4][2]={{0,0},{static_cast<double>(rasterWidth_),0},
                {0,static_cast<double>(rasterHeight_)},
                {static_cast<double>(rasterWidth_),static_cast<double>(rasterHeight_)}};
            double minX=std::numeric_limits<double>::infinity();
            double minY=std::numeric_limits<double>::infinity();
            double maxX=-std::numeric_limits<double>::infinity();
            double maxY=-std::numeric_limits<double>::infinity();
            for(const auto& corner:corners) {
                double x=0,y=0;
                GDALApplyGeoTransform(transform_,corner[0],corner[1],&x,&y);
                if(!std::isfinite(x)||!std::isfinite(y)) continue;
                minX=std::min(minX,x); minY=std::min(minY,y);
                maxX=std::max(maxX,x); maxY=std::max(maxY,y);
            }
            if(std::isfinite(minX)&&std::isfinite(minY)&&
               std::isfinite(maxX)&&std::isfinite(maxY)) {
                selectionMinX_=minX; selectionMinY_=minY;
                selectionMaxX_=maxX; selectionMaxY_=maxY;
                hasSelectionBounds_=true;
            }
        }
        std::cerr<<"LANDCOVER_READY,"<<width_<<"x"<<height_<<","<<modelSrs
                 <<",manual_regions="<<manualRegions_.size()<<"\n";
        return true;
    }

    bool mayIntersect(const osg::BoundingSphere& bound,const osg::Vec3d& origin) const {
        if(!hasSelectionBounds_) return true;
        const double radius=bound.radius();
        if(!std::isfinite(radius)||radius<0.0) return true;
        const auto center=bound.center();
        const double x=center.x()+origin.x();
        const double y=center.y()+origin.y();
        double dx=0.0;
        if(x<selectionMinX_) dx=selectionMinX_-x;
        else if(x>selectionMaxX_) dx=x-selectionMaxX_;
        double dy=0.0;
        if(y<selectionMinY_) dy=selectionMinY_-y;
        else if(y>selectionMaxY_) dy=y-selectionMaxY_;
        return std::hypot(dx,dy)<=radius+0.01+radius*1e-6;
    }

    bool writeCrestStations(const fs::path& crestLinesPath,double interval,
                            const fs::path& outputPath,std::string& error) const {
        if(!std::isfinite(interval)||interval<=0) {
            error="crest-line spacing must be a positive finite number";
            return false;
        }
        std::ifstream input(crestLinesPath);
        input.imbue(std::locale::classic());
        std::string line;
        if(!std::getline(input,line)||line!="line,u,v") {
            error="invalid crest-line selection header";
            return false;
        }
        std::map<int,std::vector<std::pair<double,double>>> crestLines;
        while(std::getline(input,line)) {
            if(line.empty()) continue;
            std::istringstream row(line);
            row.imbue(std::locale::classic());
            int lineId=0;
            char firstComma=0,secondComma=0;
            double u=0,v=0;
            if(!(row>>lineId>>firstComma>>u>>secondComma>>v)||
               firstComma!=','||secondComma!=','||lineId<0||
               !std::isfinite(u)||!std::isfinite(v)||u<0||u>1||v<0||v>1) {
                error="invalid crest-line selection row";
                return false;
            }
            row>>std::ws;
            if(!row.eof()) {
                error="unexpected data in crest-line selection row";
                return false;
            }
            crestLines[lineId].emplace_back(u,v);
        }
        if(!input.eof()) {
            error="failed while reading crest-line selection";
            return false;
        }
        if(crestLines.empty()) {
            error="crest-line selection contains no lines";
            return false;
        }
        if(manualRegions_.empty()) {
            error="crest lines require at least one manual sampling polygon";
            return false;
        }
        int expectedLineId=0;
        for(const auto& crestLine:crestLines) {
            if(crestLine.first!=expectedLineId++||crestLine.second.size()<2) {
                error="crest lines must have consecutive IDs and at least two vertices";
                return false;
            }
        }
        std::ofstream output(outputPath);
        output.imbue(std::locale::classic());
        if(!output) {
            error="cannot create crest station file: "+outputPath.string();
            return false;
        }
        output<<std::setprecision(12)<<"line,station,x,y,tx,ty\n";
        const auto insideSamplingArea=[&](double u,double v) {
            return std::any_of(manualRegions_.begin(),manualRegions_.end(),
                [&](const auto& polygon){return containsPoint(polygon,u,v);});
        };
        std::size_t totalStations=0;
        for(const auto& crestLine:crestLines) {
            const auto& normalizedPoints=crestLine.second;
            std::vector<std::pair<double,double>> worldPoints;
            worldPoints.reserve(normalizedPoints.size());
            for(const auto& normalized:normalizedPoints) {
                double x=0,y=0;
                GDALApplyGeoTransform(transform_,normalized.first*rasterWidth_,
                                      normalized.second*rasterHeight_,&x,&y);
                if(!std::isfinite(x)||!std::isfinite(y)) {
                    error="crest-line coordinate conversion produced an invalid location";
                    return false;
                }
                worldPoints.emplace_back(x,y);
            }
            double totalLength=0;
            for(std::size_t i=1;i<worldPoints.size();++i)
                totalLength+=std::hypot(worldPoints[i].first-worldPoints[i-1].first,
                                        worldPoints[i].second-worldPoints[i-1].second);
            if(!std::isfinite(totalLength)||totalLength<=1e-9) {
                error="crest line must have a non-zero length";
                return false;
            }
            std::size_t stationId=0;
            double nextDistance=0;
            double distanceAtSegmentStart=0;
            for(std::size_t i=1;i<worldPoints.size();++i) {
                const auto& start=worldPoints[i-1];
                const auto& end=worldPoints[i];
                const auto& normalizedStart=normalizedPoints[i-1];
                const auto& normalizedEnd=normalizedPoints[i];
                const double dx=end.first-start.first;
                const double dy=end.second-start.second;
                const double segmentLength=std::hypot(dx,dy);
                if(segmentLength<=1e-9) continue;
                while(nextDistance<=distanceAtSegmentStart+segmentLength+1e-9) {
                    if(nextDistance<distanceAtSegmentStart-1e-9) {
                        nextDistance+=interval;
                        continue;
                    }
                    const double ratio=std::clamp(
                        (nextDistance-distanceAtSegmentStart)/segmentLength,0.0,1.0);
                    const double u=normalizedStart.first+
                        (normalizedEnd.first-normalizedStart.first)*ratio;
                    const double v=normalizedStart.second+
                        (normalizedEnd.second-normalizedStart.second)*ratio;
                    if(insideSamplingArea(u,v)) {
                        output<<crestLine.first<<","<<stationId++<<","
                              <<start.first+dx*ratio<<","<<start.second+dy*ratio<<","
                              <<dx/segmentLength<<","<<dy/segmentLength<<"\n";
                        ++totalStations;
                    }
                    nextDistance+=interval;
                }
                distanceAtSegmentStart+=segmentLength;
            }
            if(nextDistance<totalLength-1e-9) {
                const auto& normalizedEnd=normalizedPoints.back();
                if(insideSamplingArea(normalizedEnd.first,normalizedEnd.second)) {
                    double tangentX=0,tangentY=0;
                    for(std::size_t i=worldPoints.size()-1;i>0;--i) {
                        const double dx=worldPoints[i].first-worldPoints[i-1].first;
                        const double dy=worldPoints[i].second-worldPoints[i-1].second;
                        const double segmentLength=std::hypot(dx,dy);
                        if(segmentLength<=1e-9) continue;
                        tangentX=dx/segmentLength;
                        tangentY=dy/segmentLength;
                        break;
                    }
                    output<<crestLine.first<<","<<stationId<<","
                          <<worldPoints.back().first<<","<<worldPoints.back().second<<","
                          <<tangentX<<","<<tangentY<<"\n";
                    ++totalStations;
                }
            }
        }
        if(!output||totalStations==0) {
            error="failed to write crest-line stations";
            return false;
        }
        return true;
    }

    LandCoverPointStatus classify(double x,double y) const {
        const double pixel=inverseTransform_[0]+inverseTransform_[1]*x+inverseTransform_[2]*y;
        const double line=inverseTransform_[3]+inverseTransform_[4]*x+inverseTransform_[5]*y;
        if(!std::isfinite(pixel)||!std::isfinite(line)||pixel<0||line<0||
           pixel>=rasterWidth_||line>=rasterHeight_) return LandCoverPointStatus::OutsideImage;
        const int maskX=std::min(width_-1,static_cast<int>(pixel*width_/rasterWidth_));
        const int maskY=std::min(height_-1,static_cast<int>(line*height_/rasterHeight_));
        const auto index=static_cast<std::size_t>(maskY)*width_+maskX;
        if(!coverage_[index]) return LandCoverPointStatus::OutsideImage;
        if(!manualRegions_.empty()) {
            const double normalizedX=pixel/rasterWidth_;
            const double normalizedY=line/rasterHeight_;
            return std::any_of(manualRegions_.begin(),manualRegions_.end(),
                [&](const auto& polygon){return containsPoint(polygon,normalizedX,normalizedY);})
                ?LandCoverPointStatus::Keep:LandCoverPointStatus::ClassExcluded;
        }
        return mask_[index]?LandCoverPointStatus::Keep:LandCoverPointStatus::ClassExcluded;
    }

    void manualRegionBoundaryPoint(double x,double y,double& distance,
                                   double& boundaryX,double& boundaryY) const {
        distance=-1.0;
        boundaryX=-1.0;
        boundaryY=-1.0;
        if(manualRegionsWorld_.empty()) return;
        double minimumDistanceSquared=std::numeric_limits<double>::infinity();
        for(const auto& polygon:manualRegionsWorld_) {
            for(std::size_t i=0,j=polygon.size()-1;i<polygon.size();j=i++) {
                const auto& start=polygon[j];
                const auto& end=polygon[i];
                const double dx=end.first-start.first;
                const double dy=end.second-start.second;
                const double lengthSquared=dx*dx+dy*dy;
                const double ratio=lengthSquared>0
                    ?std::clamp(((x-start.first)*dx+(y-start.second)*dy)/lengthSquared,0.0,1.0)
                    :0.0;
                const double projectedX=start.first+ratio*dx;
                const double projectedY=start.second+ratio*dy;
                const double differenceX=x-projectedX;
                const double differenceY=y-projectedY;
                const double distanceSquared=differenceX*differenceX+differenceY*differenceY;
                if(distanceSquared<minimumDistanceSquared) {
                    minimumDistanceSquared=distanceSquared;
                    boundaryX=projectedX;
                    boundaryY=projectedY;
                }
            }
        }
        distance=std::sqrt(minimumDistanceSquared);
    }

private:
    static bool containsPoint(const std::vector<std::pair<double,double>>& polygon,double x,double y) {
        bool inside=false;
        for(std::size_t i=0,j=polygon.size()-1;i<polygon.size();j=i++) {
            const auto& a=polygon[j];
            const auto& b=polygon[i];
            const double cross=(x-a.first)*(b.second-a.second)-(y-a.second)*(b.first-a.first);
            const double dot=(x-a.first)*(x-b.first)+(y-a.second)*(y-b.second);
            if(std::abs(cross)<1e-10&&dot<=0) return true;
            if((a.second>y)!=(b.second>y)&&
               x<(b.first-a.first)*(y-a.second)/(b.second-a.second)+a.first)
                inside=!inside;
        }
        return inside;
    }

    bool loadManualRegions(const fs::path& path,std::string& error) {
        std::ifstream input(path);
        if(!input) {
            error="cannot open manual selection file: "+path.string();
            return false;
        }
        std::map<int,std::vector<std::pair<double,double>>> regions;
        std::string line;
        bool firstLine=true;
        while(std::getline(input,line)) {
            if(line.empty()) continue;
            if(firstLine&&line=="polygon,u,v") {
                firstLine=false;
                continue;
            }
            firstLine=false;
            std::istringstream row(line);
            row.imbue(std::locale::classic());
            int polygon=0;
            char firstComma=0,secondComma=0;
            double x=0,y=0;
            if(!(row>>polygon>>firstComma>>x>>secondComma>>y)||
               firstComma!=','||secondComma!=','||polygon<0||
               !std::isfinite(x)||!std::isfinite(y)||x<0||x>1||y<0||y>1) {
                error="invalid manual selection row";
                return false;
            }
            row>>std::ws;
            if(!row.eof()) {
                error="unexpected data in manual selection row";
                return false;
            }
            regions[polygon].emplace_back(x,y);
        }
        if(regions.empty()) {
            error="manual selection contains no regions";
            return false;
        }
        int expectedIndex=0;
        for(auto& region:regions) {
            if(region.first!=expectedIndex++||region.second.size()<3) {
                error="manual selection polygons must have consecutive IDs and at least three vertices";
                return false;
            }
            std::vector<std::pair<double,double>> worldPolygon;
            worldPolygon.reserve(region.second.size());
            for(const auto& normalized:region.second) {
                double worldX=0,worldY=0;
                GDALApplyGeoTransform(transform_,normalized.first*rasterWidth_,
                    normalized.second*rasterHeight_,&worldX,&worldY);
                if(!std::isfinite(worldX)||!std::isfinite(worldY)) {
                    error="manual selection polygon could not be transformed to model coordinates";
                    return false;
                }
                worldPolygon.emplace_back(worldX,worldY);
            }
            manualRegions_.push_back(std::move(region.second));
            manualRegionsWorld_.push_back(std::move(worldPolygon));
        }
        return true;
    }

    int rasterWidth_=0;
    int rasterHeight_=0;
    int width_=0;
    int height_=0;
    double inverseTransform_[6]{};
    double transform_[6]{};
    std::vector<std::uint8_t> mask_;
    std::vector<std::uint8_t> coverage_;
    std::vector<std::vector<std::pair<double,double>>> manualRegions_;
    std::vector<std::vector<std::pair<double,double>>> manualRegionsWorld_;
    bool hasSelectionBounds_=false;
    double selectionMinX_=0.0;
    double selectionMinY_=0.0;
    double selectionMaxX_=0.0;
    double selectionMaxY_=0.0;
};

static bool readImageCoordinateSystem(const fs::path& imagePath,std::string& srs,std::string& error) {
    GDALAllRegister();
    auto* rawDataset=static_cast<GDALDataset*>(GDALOpen(imagePath.u8string().c_str(),GA_ReadOnly));
    if(!rawDataset) {
        error="cannot open image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> dataset(rawDataset,[](GDALDataset* p){GDALClose(p);});
    const auto* rawSrs=dataset->GetSpatialRef();
    if(!rawSrs) {
        error="image coordinate reference system is missing";
        return false;
    }
    OGRSpatialReference normalized(*rawSrs);
    normalized.SetAxisMappingStrategy(OAMS_TRADITIONAL_GIS_ORDER);
    normalized.AutoIdentifyEPSG();
    const char* authority=normalized.GetAuthorityName(nullptr);
    const char* code=normalized.GetAuthorityCode(nullptr);
    if(authority&&code&&*authority&&*code) {
        srs=std::string(authority)+":"+code;
        return true;
    }
    char* wkt=nullptr;
    if(normalized.exportToWkt(&wkt)!=OGRERR_NONE||!wkt) {
        if(wkt) CPLFree(wkt);
        error="cannot export image coordinate reference system";
        return false;
    }
    srs=wkt;
    CPLFree(wkt);
    return true;
}

static void configureGdalData(const fs::path& executableDir) {
    const std::string gdalData=(executableDir/"gdal-data").u8string();
    const std::string projData=(executableDir/"proj-data").u8string();
    CPLSetConfigOption("GDAL_DATA",gdalData.c_str());
    CPLSetConfigOption("PROJ_DATA",projData.c_str());
    CPLSetConfigOption("PROJ_LIB",projData.c_str());
}

static std::string lowercaseFileExtension(const fs::path& path) {
    std::string extension=path.extension().string();
    std::transform(extension.begin(),extension.end(),extension.begin(),
        [](unsigned char ch){return static_cast<char>(std::tolower(ch));});
    return extension;
}

static void writeLittleEndian16(std::ostream& output,std::uint16_t value) {
    const unsigned char bytes[2]={static_cast<unsigned char>(value&0xFF),
                                  static_cast<unsigned char>((value>>8)&0xFF)};
    output.write(reinterpret_cast<const char*>(bytes),2);
}

static void writeLittleEndian32(std::ostream& output,std::uint32_t value) {
    const unsigned char bytes[4]={static_cast<unsigned char>(value&0xFF),
                                  static_cast<unsigned char>((value>>8)&0xFF),
                                  static_cast<unsigned char>((value>>16)&0xFF),
                                  static_cast<unsigned char>((value>>24)&0xFF)};
    output.write(reinterpret_cast<const char*>(bytes),4);
}

static bool createPreviewBmp(const fs::path& sourcePath,const fs::path& outputPath,
                             std::string& error) {
    GDALAllRegister();
    auto* rawSource=static_cast<GDALDataset*>(GDALOpen(sourcePath.u8string().c_str(),GA_ReadOnly));
    if(!rawSource) {
        error="cannot open image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> source(rawSource,[](GDALDataset* p){GDALClose(p);});
    const int sourceWidth=source->GetRasterXSize();
    const int sourceHeight=source->GetRasterYSize();
    const int sourceBands=source->GetRasterCount();
    if(sourceWidth<=0||sourceHeight<=0||sourceBands<1) {
        error="image dimensions or raster bands are invalid";
        return false;
    }
    const bool hasRgb=sourceBands>=3;
    const int alphaBand=hasRgb
        ?sourceBands>=4&&source->GetRasterBand(4)->GetColorInterpretation()==GCI_AlphaBand?4:0
        :sourceBands>=2&&source->GetRasterBand(2)->GetColorInterpretation()==GCI_AlphaBand?2:0;
    const std::size_t width=static_cast<std::size_t>(sourceWidth);
    const std::size_t height=static_cast<std::size_t>(sourceHeight);
    const std::uint64_t rowStride=((static_cast<std::uint64_t>(width)*3+3)/4)*4;
    const std::uint64_t imageSize=rowStride*height;
    const std::uint64_t fileSize=54+imageSize;
    if(imageSize>std::numeric_limits<std::uint32_t>::max()||
       fileSize>std::numeric_limits<std::uint32_t>::max()) {
        error="image is too large for an uncompressed BMP preview";
        return false;
    }

    int hasNoData=FALSE;
    double noData=0;
    double low=0;
    double high=0;
    if(!hasRgb) {
        GDALRasterBand* grayBand=source->GetRasterBand(1);
        noData=grayBand->GetNoDataValue(&hasNoData);
        const double sampleScale=std::min(1.0,
            std::sqrt(2000000.0/(static_cast<double>(width)*height)));
        const int sampleWidth=std::clamp(
            static_cast<int>(std::lround(width*sampleScale)),1,sourceWidth);
        const int sampleHeight=std::clamp(
            static_cast<int>(std::lround(height*sampleScale)),1,sourceHeight);
        std::vector<double> samples(static_cast<std::size_t>(sampleWidth)*sampleHeight);
        GDALRasterIOExtraArg sampleExtra;
        INIT_RASTERIO_EXTRA_ARG(sampleExtra);
        sampleExtra.eResampleAlg=GRIORA_NearestNeighbour;
        if(grayBand->RasterIO(GF_Read,0,0,sourceWidth,sourceHeight,samples.data(),
                              sampleWidth,sampleHeight,GDT_Float64,0,0,&sampleExtra)!=CE_None) {
            error="cannot sample single-band image preview pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
        std::vector<double> validValues;
        validValues.reserve(samples.size());
        for(double value:samples)
            if(std::isfinite(value)&&(!hasNoData||
               (std::isnan(noData)?!std::isnan(value):value!=noData)))
                validValues.push_back(value);
        if(validValues.empty()) {
            error="single-band image contains no valid pixels";
            return false;
        }
        std::sort(validValues.begin(),validValues.end());
        low=validValues[(validValues.size()-1)*2/100];
        high=validValues[(validValues.size()-1)*98/100];
        if(!(high>low)) {
            low=validValues.front();
            high=validValues.back();
        }
    }

    std::ofstream output(outputPath,std::ios::binary);
    if(!output) {
        error="cannot create preview image file";
        return false;
    }
    output.write("BM",2);
    writeLittleEndian32(output,static_cast<std::uint32_t>(fileSize));
    writeLittleEndian16(output,0);
    writeLittleEndian16(output,0);
    writeLittleEndian32(output,54);
    writeLittleEndian32(output,40);
    writeLittleEndian32(output,static_cast<std::uint32_t>(width));
    writeLittleEndian32(output,static_cast<std::uint32_t>(height));
    writeLittleEndian16(output,1);
    writeLittleEndian16(output,24);
    writeLittleEndian32(output,0);
    writeLittleEndian32(output,static_cast<std::uint32_t>(imageSize));
    writeLittleEndian32(output,2835);
    writeLittleEndian32(output,2835);
    writeLittleEndian32(output,0);
    writeLittleEndian32(output,0);
    if(!output) {
        error="cannot write preview image header";
        return false;
    }

    const std::uint64_t bytesPerPixel=hasRgb?3:8;
    const int chunkRows=std::clamp(
        static_cast<int>(16*1024*1024/(width*bytesPerPixel)),1,sourceHeight);
    const int background=38;
    std::vector<std::uint8_t> rgbChunk;
    std::vector<std::uint8_t> alphaChunk;
    std::vector<double> grayChunk;
    std::vector<std::uint8_t> row(static_cast<std::size_t>(rowStride));
    const double range=high-low;
    for(int bottom=sourceHeight;bottom>0;) {
        const int rows=std::min(chunkRows,bottom);
        const int y=bottom-rows;
        if(hasRgb) {
            rgbChunk.resize(static_cast<std::size_t>(rows)*width*3);
            const int bands[3]={1,2,3};
            if(source->RasterIO(GF_Read,0,y,sourceWidth,rows,rgbChunk.data(),
                                sourceWidth,rows,GDT_Byte,3,bands,3,
                                static_cast<GSpacing>(width)*3,1,nullptr)!=CE_None) {
                error="cannot read image preview pixels: "+std::string(CPLGetLastErrorMsg());
                return false;
            }
        } else {
            grayChunk.resize(static_cast<std::size_t>(rows)*width);
            if(source->GetRasterBand(1)->RasterIO(GF_Read,0,y,sourceWidth,rows,
                                                  grayChunk.data(),sourceWidth,rows,
                                                  GDT_Float64,0,0,nullptr)!=CE_None) {
                error="cannot read single-band image preview pixels: "+std::string(CPLGetLastErrorMsg());
                return false;
            }
        }
        if(alphaBand>0) {
            alphaChunk.resize(static_cast<std::size_t>(rows)*width);
            if(source->GetRasterBand(alphaBand)->RasterIO(GF_Read,0,y,sourceWidth,rows,
                                                          alphaChunk.data(),sourceWidth,rows,
                                                          GDT_Byte,0,0,nullptr)!=CE_None) {
                error="cannot read image alpha channel: "+std::string(CPLGetLastErrorMsg());
                return false;
            }
        }
        for(int r=rows-1;r>=0;--r) {
            std::fill(row.begin(),row.end(),0);
            std::uint8_t* destination=row.data();
            const std::uint8_t* alpha=alphaBand>0
                ?alphaChunk.data()+static_cast<std::size_t>(r)*width:nullptr;
            if(hasRgb) {
                const std::uint8_t* sourcePixels=rgbChunk.data()+static_cast<std::size_t>(r)*width*3;
                for(std::size_t x=0;x<width;++x) {
                    int red=sourcePixels[x*3];
                    int green=sourcePixels[x*3+1];
                    int blue=sourcePixels[x*3+2];
                    if(alpha) {
                        const int a=alpha[x];
                        if(a<255) {
                            red=(red*a+background*(255-a)+127)/255;
                            green=(green*a+background*(255-a)+127)/255;
                            blue=(blue*a+background*(255-a)+127)/255;
                        }
                    }
                    destination[x*3]=static_cast<std::uint8_t>(blue);
                    destination[x*3+1]=static_cast<std::uint8_t>(green);
                    destination[x*3+2]=static_cast<std::uint8_t>(red);
                }
            } else {
                const double* sourceValues=grayChunk.data()+static_cast<std::size_t>(r)*width;
                for(std::size_t x=0;x<width;++x) {
                    const double value=sourceValues[x];
                    const bool valid=std::isfinite(value)&&(!hasNoData||
                        (std::isnan(noData)?!std::isnan(value):value!=noData));
                    int gray=!valid?0:range>0
                        ?static_cast<int>(std::lround(std::clamp((value-low)/range,0.0,1.0)*255.0))
                        :127;
                    if(alpha) {
                        const int a=alpha[x];
                        if(a<255) gray=(gray*a+background*(255-a)+127)/255;
                    }
                    destination[x*3]=static_cast<std::uint8_t>(gray);
                    destination[x*3+1]=static_cast<std::uint8_t>(gray);
                    destination[x*3+2]=static_cast<std::uint8_t>(gray);
                }
            }
            output.write(reinterpret_cast<const char*>(destination),
                         static_cast<std::streamsize>(rowStride));
        }
        if(!output) {
            error="cannot write preview image data";
            return false;
        }
        bottom=y;
    }
    output.close();
    if(!output) {
        error="cannot finalize preview image";
        return false;
    }
    return true;
}

static bool createGeoTiffPreview(const fs::path& sourcePath,const fs::path& outputPath,
                                 int maxWidth,int maxHeight,std::string& error) {
    GDALAllRegister();
    auto* rawSource=static_cast<GDALDataset*>(GDALOpen(sourcePath.u8string().c_str(),GA_ReadOnly));
    if(!rawSource) {
        error="cannot open image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> source(rawSource,[](GDALDataset* p){GDALClose(p);});
    const int sourceWidth=source->GetRasterXSize();
    const int sourceHeight=source->GetRasterYSize();
    const int sourceBands=source->GetRasterCount();
    if(sourceWidth<=0||sourceHeight<=0||sourceBands<1||maxWidth<=0||maxHeight<=0) {
        error="image dimensions or raster bands are invalid";
        return false;
    }
    const bool hasRgb=sourceBands>=3;
    const int alphaBand=hasRgb
        ?sourceBands>=4&&source->GetRasterBand(4)->GetColorInterpretation()==GCI_AlphaBand?4:0
        :sourceBands>=2&&source->GetRasterBand(2)->GetColorInterpretation()==GCI_AlphaBand?2:0;
    const int channels=alphaBand>0?4:3;
    const double scale=std::min({1.0,static_cast<double>(maxWidth)/sourceWidth,
                                static_cast<double>(maxHeight)/sourceHeight});
    const int width=std::max(1,static_cast<int>(std::lround(sourceWidth*scale)));
    const int height=std::max(1,static_cast<int>(std::lround(sourceHeight*scale)));
    std::vector<std::uint8_t> pixels(static_cast<std::size_t>(width)*height*channels);
    GDALRasterIOExtraArg extra;
    INIT_RASTERIO_EXTRA_ARG(extra);
    extra.eResampleAlg=GRIORA_Average;
    if(hasRgb) {
        int bands[4]={1,2,3,alphaBand};
        if(source->RasterIO(GF_Read,0,0,sourceWidth,sourceHeight,pixels.data(),width,height,
                            GDT_Byte,channels,bands,channels,
                            static_cast<GSpacing>(width)*channels,1,&extra)!=CE_None) {
            error="cannot read image preview pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
    } else {
        std::vector<double> values(static_cast<std::size_t>(width)*height);
        auto* grayBand=source->GetRasterBand(1);
        if(grayBand->RasterIO(GF_Read,0,0,sourceWidth,sourceHeight,values.data(),width,height,
                              GDT_Float64,0,0,&extra)!=CE_None) {
            error="cannot read single-band image preview pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
        int hasNoData=FALSE;
        const double noData=grayBand->GetNoDataValue(&hasNoData);
        std::fill(pixels.begin(),pixels.end(),255);
        std::vector<double> validValues;
        validValues.reserve(values.size());
        for(double value:values)
            if(std::isfinite(value)&&(!hasNoData||
               (std::isnan(noData)?!std::isnan(value):value!=noData)))
                validValues.push_back(value);
        if(validValues.empty()) {
            error="single-band image contains no valid pixels";
            return false;
        }
        std::sort(validValues.begin(),validValues.end());
        const std::size_t lowIndex=(validValues.size()-1)*2/100;
        const std::size_t highIndex=(validValues.size()-1)*98/100;
        double low=validValues[lowIndex];
        double high=validValues[highIndex];
        if(!(high>low)) {
            low=validValues.front();
            high=validValues.back();
        }
        const double range=high-low;
        for(std::size_t i=0;i<values.size();++i) {
            const double value=values[i];
            const bool valid=std::isfinite(value)&&(!hasNoData||
                (std::isnan(noData)?!std::isnan(value):value!=noData));
            const std::uint8_t gray=!valid?0:range>0
                ?static_cast<std::uint8_t>(std::lround(std::clamp((value-low)/range,0.0,1.0)*255.0))
                :static_cast<std::uint8_t>(127);
            const std::size_t offset=i*channels;
            pixels[offset]=gray;
            pixels[offset+1]=gray;
            pixels[offset+2]=gray;
        }
        if(alphaBand>0&&source->GetRasterBand(alphaBand)->RasterIO(
                GF_Read,0,0,sourceWidth,sourceHeight,pixels.data()+3,width,height,
                GDT_Byte,channels,static_cast<GSpacing>(width)*channels,&extra)!=CE_None) {
            error="cannot read image alpha channel: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
    }
    GDALDriver* memoryDriver=GetGDALDriverManager()->GetDriverByName("MEM");
    GDALDriver* pngDriver=GetGDALDriverManager()->GetDriverByName("PNG");
    if(!memoryDriver||!pngDriver) {
        error="GDAL memory or PNG driver is unavailable";
        return false;
    }
    auto* rawOutput=memoryDriver->Create("",width,height,channels,GDT_Byte,nullptr);
    if(!rawOutput) {
        error="cannot create preview image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> memory(rawOutput,[](GDALDataset* p){GDALClose(p);});
    memory->GetRasterBand(1)->SetColorInterpretation(GCI_RedBand);
    memory->GetRasterBand(2)->SetColorInterpretation(GCI_GreenBand);
    memory->GetRasterBand(3)->SetColorInterpretation(GCI_BlueBand);
    if(alphaBand>0) memory->GetRasterBand(4)->SetColorInterpretation(GCI_AlphaBand);
    int outputBands[4]={1,2,3,4};
    if(memory->RasterIO(GF_Write,0,0,width,height,pixels.data(),width,height,GDT_Byte,
                        channels,outputBands,channels,
                        static_cast<GSpacing>(width)*channels,1,nullptr)!=CE_None) {
        error="cannot write preview image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    auto* png=pngDriver->CreateCopy(outputPath.u8string().c_str(),memory.get(),FALSE,nullptr,nullptr,nullptr);
    if(!png) {
        error="cannot save preview image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    GDALClose(png);
    return true;
}

static bool computeGrayPreviewRange(GDALDataset* source,int sourceWidth,int sourceHeight,
                                    bool& hasNoData,double& noData,double& low,double& high,
                                    std::string& error) {
    GDALRasterBand* grayBand=source->GetRasterBand(1);
    int hasNoDataFlag=FALSE;
    noData=grayBand->GetNoDataValue(&hasNoDataFlag);
    hasNoData=hasNoDataFlag!=FALSE;
    const double sampleScale=std::min(1.0,
        std::sqrt(2000000.0/(static_cast<double>(sourceWidth)*sourceHeight)));
    const int sampleWidth=std::clamp(
        static_cast<int>(std::lround(sourceWidth*sampleScale)),1,sourceWidth);
    const int sampleHeight=std::clamp(
        static_cast<int>(std::lround(sourceHeight*sampleScale)),1,sourceHeight);
    std::vector<double> samples(static_cast<std::size_t>(sampleWidth)*sampleHeight);
    GDALRasterIOExtraArg sampleExtra;
    INIT_RASTERIO_EXTRA_ARG(sampleExtra);
    sampleExtra.eResampleAlg=GRIORA_NearestNeighbour;
    if(grayBand->RasterIO(GF_Read,0,0,sourceWidth,sourceHeight,samples.data(),
                          sampleWidth,sampleHeight,GDT_Float64,0,0,&sampleExtra)!=CE_None) {
        error="cannot sample single-band image preview pixels: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::vector<double> validValues;
    validValues.reserve(samples.size());
    for(double value:samples)
        if(std::isfinite(value)&&(!hasNoData||
           (std::isnan(noData)?!std::isnan(value):value!=noData)))
            validValues.push_back(value);
    if(validValues.empty()) {
        error="single-band image contains no valid pixels";
        return false;
    }
    std::sort(validValues.begin(),validValues.end());
    low=validValues[(validValues.size()-1)*2/100];
    high=validValues[(validValues.size()-1)*98/100];
    if(!(high>low)) {
        low=validValues.front();
        high=validValues.back();
    }
    return true;
}

static bool renderBmpRegion(GDALDataset* source,int sourceWidth,int sourceHeight,
                            bool hasRgb,int alphaBand,bool hasNoData,double noData,
                            double low,double high,int sourceX,int sourceY,
                            int sourceRegionWidth,int sourceRegionHeight,
                            int outputWidth,int outputHeight,
                            const fs::path& outputPath,std::string& error) {
    if(sourceX<0||sourceY<0||sourceRegionWidth<=0||sourceRegionHeight<=0||
       outputWidth<=0||outputHeight<=0||
       sourceX>sourceWidth-sourceRegionWidth||sourceY>sourceHeight-sourceRegionHeight) {
        error="invalid source rectangle";
        return false;
    }
    if(static_cast<std::uint64_t>(outputWidth)*outputHeight>64ULL*1024*1024) {
        error="requested view is too large";
        return false;
    }
    const std::uint64_t rowStride=((static_cast<std::uint64_t>(outputWidth)*3+3)/4)*4;
    const std::uint64_t imageSize=rowStride*outputHeight;
    const std::uint64_t fileSize=54+imageSize;
    if(imageSize>std::numeric_limits<std::uint32_t>::max()||
       fileSize>std::numeric_limits<std::uint32_t>::max()) {
        error="requested view is too large for BMP";
        return false;
    }

    GDALRasterIOExtraArg extra;
    INIT_RASTERIO_EXTRA_ARG(extra);
    extra.eResampleAlg=(outputWidth<sourceRegionWidth||outputHeight<sourceRegionHeight)
        ?GRIORA_Average:GRIORA_NearestNeighbour;
    const std::size_t outputPixels=static_cast<std::size_t>(outputWidth)*outputHeight;
    std::vector<std::uint8_t> rgb;
    std::vector<double> gray;
    if(hasRgb) {
        rgb.resize(outputPixels*3);
        const int bands[3]={1,2,3};
        if(source->RasterIO(GF_Read,sourceX,sourceY,sourceRegionWidth,sourceRegionHeight,
                            rgb.data(),outputWidth,outputHeight,GDT_Byte,3,bands,3,
                            static_cast<GSpacing>(outputWidth)*3,1,&extra)!=CE_None) {
            error="cannot read image preview pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
    } else {
        gray.resize(outputPixels);
        if(source->GetRasterBand(1)->RasterIO(GF_Read,sourceX,sourceY,
                                              sourceRegionWidth,sourceRegionHeight,
                                              gray.data(),outputWidth,outputHeight,
                                              GDT_Float64,0,0,&extra)!=CE_None) {
            error="cannot read single-band image preview pixels: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
    }
    std::vector<std::uint8_t> alpha;
    if(alphaBand>0) {
        alpha.resize(outputPixels);
        if(source->GetRasterBand(alphaBand)->RasterIO(GF_Read,sourceX,sourceY,
                                                      sourceRegionWidth,sourceRegionHeight,
                                                      alpha.data(),outputWidth,outputHeight,
                                                      GDT_Byte,0,0,&extra)!=CE_None) {
            error="cannot read image alpha channel: "+std::string(CPLGetLastErrorMsg());
            return false;
        }
    }

    std::ofstream output(outputPath,std::ios::binary);
    if(!output) {
        error="cannot create preview image file";
        return false;
    }
    output.write("BM",2);
    writeLittleEndian32(output,static_cast<std::uint32_t>(fileSize));
    writeLittleEndian16(output,0);
    writeLittleEndian16(output,0);
    writeLittleEndian32(output,54);
    writeLittleEndian32(output,40);
    writeLittleEndian32(output,static_cast<std::uint32_t>(outputWidth));
    writeLittleEndian32(output,static_cast<std::uint32_t>(outputHeight));
    writeLittleEndian16(output,1);
    writeLittleEndian16(output,24);
    writeLittleEndian32(output,0);
    writeLittleEndian32(output,static_cast<std::uint32_t>(imageSize));
    writeLittleEndian32(output,2835);
    writeLittleEndian32(output,2835);
    writeLittleEndian32(output,0);
    writeLittleEndian32(output,0);
    if(!output) {
        error="cannot write preview image header";
        return false;
    }

    const int background=38;
    const double range=high-low;
    std::vector<std::uint8_t> row(static_cast<std::size_t>(rowStride));
    for(int r=outputHeight-1;r>=0;--r) {
        std::fill(row.begin(),row.end(),0);
        std::uint8_t* destination=row.data();
        const std::size_t rowOffset=static_cast<std::size_t>(r)*outputWidth;
        const std::uint8_t* alphaRow=alpha.empty()?nullptr:alpha.data()+rowOffset;
        if(hasRgb) {
            const std::uint8_t* pixels=rgb.data()+rowOffset*3;
            for(int x=0;x<outputWidth;++x) {
                int red=pixels[x*3];
                int green=pixels[x*3+1];
                int blue=pixels[x*3+2];
                if(alphaRow) {
                    const int a=alphaRow[x];
                    if(a<255) {
                        red=(red*a+background*(255-a)+127)/255;
                        green=(green*a+background*(255-a)+127)/255;
                        blue=(blue*a+background*(255-a)+127)/255;
                    }
                }
                destination[x*3]=static_cast<std::uint8_t>(blue);
                destination[x*3+1]=static_cast<std::uint8_t>(green);
                destination[x*3+2]=static_cast<std::uint8_t>(red);
            }
        } else {
            const double* values=gray.data()+rowOffset;
            for(int x=0;x<outputWidth;++x) {
                const double value=values[x];
                const bool valid=std::isfinite(value)&&(!hasNoData||
                    (std::isnan(noData)?!std::isnan(value):value!=noData));
                int shade=!valid?0:range>0
                    ?static_cast<int>(std::lround(std::clamp((value-low)/range,0.0,1.0)*255.0))
                    :127;
                if(alphaRow) {
                    const int a=alphaRow[x];
                    if(a<255) shade=(shade*a+background*(255-a)+127)/255;
                }
                destination[x*3]=static_cast<std::uint8_t>(shade);
                destination[x*3+1]=static_cast<std::uint8_t>(shade);
                destination[x*3+2]=static_cast<std::uint8_t>(shade);
            }
        }
        output.write(reinterpret_cast<const char*>(destination),
                     static_cast<std::streamsize>(rowStride));
        if(!output) {
            error="cannot write preview image data";
            return false;
        }
    }
    output.close();
    if(!output) {
        error="cannot finalize preview image";
        return false;
    }
    return true;
}

static std::string neutralizeProtocolText(std::string text) {
    for(char& ch:text) {
        if(ch==','||ch=='\r'||ch=='\n') ch=';';
    }
    return text;
}

static int runViewServer(const fs::path& sourcePath,const fs::path& outputDirectory) {
    GDALAllRegister();
    auto* rawSource=static_cast<GDALDataset*>(GDALOpen(sourcePath.u8string().c_str(),GA_ReadOnly));
    if(!rawSource) {
        std::cout<<"VIEW_SERVER_ERROR,"
                 <<neutralizeProtocolText("cannot open image: "+std::string(CPLGetLastErrorMsg()))
                 <<"\n"<<std::flush;
        return 11;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> source(rawSource,[](GDALDataset* p){GDALClose(p);});
    const int sourceWidth=source->GetRasterXSize();
    const int sourceHeight=source->GetRasterYSize();
    const int sourceBands=source->GetRasterCount();
    if(sourceWidth<=0||sourceHeight<=0||sourceBands<1) {
        std::cout<<"VIEW_SERVER_ERROR,image dimensions or raster bands are invalid\n"<<std::flush;
        return 11;
    }
    const bool hasRgb=sourceBands>=3;
    const int alphaBand=hasRgb
        ?sourceBands>=4&&source->GetRasterBand(4)->GetColorInterpretation()==GCI_AlphaBand?4:0
        :sourceBands>=2&&source->GetRasterBand(2)->GetColorInterpretation()==GCI_AlphaBand?2:0;
    bool hasNoData=false;
    double noData=0;
    double low=0;
    double high=0;
    if(!hasRgb) {
        std::string rangeError;
        if(!computeGrayPreviewRange(source.get(),sourceWidth,sourceHeight,
                                    hasNoData,noData,low,high,rangeError)) {
            std::cout<<"VIEW_SERVER_ERROR,"
                     <<neutralizeProtocolText(rangeError)<<"\n"<<std::flush;
            return 11;
        }
    }
    std::error_code directoryError;
    fs::create_directories(outputDirectory,directoryError);
    if(directoryError) {
        std::cout<<"VIEW_SERVER_ERROR,"
                 <<neutralizeProtocolText("cannot create tile directory: "+directoryError.message())
                 <<"\n"<<std::flush;
        return 11;
    }
    std::cout<<"READY,"<<sourceWidth<<","<<sourceHeight<<","<<sourceBands<<"\n"<<std::flush;

    std::string line;
    while(std::getline(std::cin,line)) {
        while(!line.empty()&&(line.back()=='\r'||line.back()==' '||line.back()=='\t'))
            line.pop_back();
        if(line.empty()) continue;
        if(line=="QUIT") break;
        std::string requestId;
        int sourceX=0,sourceY=0,sourceRegionWidth=0,sourceRegionHeight=0;
        int outputWidth=0,outputHeight=0;
        std::istringstream request(line);
        request.imbue(std::locale::classic());
        std::getline(request,requestId,',');
        char separators[5]{};
        bool parsed=static_cast<bool>(
            request>>sourceX>>separators[0]>>sourceY>>separators[1]>>sourceRegionWidth
                   >>separators[2]>>sourceRegionHeight>>separators[3]>>outputWidth
                   >>separators[4]>>outputHeight);
        const bool validId=!requestId.empty()&&requestId.size()<=32&&
            std::all_of(requestId.begin(),requestId.end(),
                        [](unsigned char ch){return std::isdigit(ch)!=0;});
        const bool validSeparators=std::all_of(std::begin(separators),std::end(separators),
            [](char ch){return ch==',';});
        if(!parsed||!validId||!validSeparators) {
            std::cout<<"ERR,0,invalid request\n"<<std::flush;
            continue;
        }
        try {
            std::string renderError;
            const fs::path outputPath=outputDirectory/("view_"+requestId+".bmp");
            if(renderBmpRegion(source.get(),sourceWidth,sourceHeight,hasRgb,alphaBand,
                               hasNoData,noData,low,high,sourceX,sourceY,
                               sourceRegionWidth,sourceRegionHeight,outputWidth,outputHeight,
                               outputPath,renderError)) {
                std::cout<<"OK,"<<requestId<<"\n"<<std::flush;
            } else {
                std::cout<<"ERR,"<<requestId<<","
                         <<neutralizeProtocolText(renderError)<<"\n"<<std::flush;
            }
        } catch(const std::exception& ex) {
            std::cout<<"ERR,"<<requestId<<","<<neutralizeProtocolText(ex.what())<<"\n"<<std::flush;
        }
    }
    return 0;
}

static bool mapImageCoordinates(const fs::path& imagePath,const std::string& sourceCrs,
                                const fs::path& inputPath,const fs::path& outputPath,
                                std::string& error) {
    GDALAllRegister();
    auto* rawDataset=static_cast<GDALDataset*>(GDALOpen(imagePath.u8string().c_str(),GA_ReadOnly));
    if(!rawDataset) {
        error="cannot open image: "+std::string(CPLGetLastErrorMsg());
        return false;
    }
    std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> dataset(rawDataset,[](GDALDataset* p){GDALClose(p);});
    const OGRSpatialReference* imageSrs=dataset->GetSpatialRef();
    if(!imageSrs) {
        error="image has no coordinate reference system";
        return false;
    }
    double inverseTransform[6];
    double transform[6];
    if(dataset->GetGeoTransform(transform)!=CE_None||!GDALInvGeoTransform(transform,inverseTransform)) {
        error="image has no usable georeferencing transform";
        return false;
    }

    OGRSpatialReference targetSrs(*imageSrs);
    targetSrs.SetAxisMappingStrategy(OAMS_TRADITIONAL_GIS_ORDER);
    OGRSpatialReference sourceSrs;
    sourceSrs.SetAxisMappingStrategy(OAMS_TRADITIONAL_GIS_ORDER);
    std::unique_ptr<OGRCoordinateTransformation,void(*)(OGRCoordinateTransformation*)> coordinateTransform(
        nullptr,[](OGRCoordinateTransformation* p){if(p) OCTDestroyCoordinateTransformation(p);});
    if(sourceCrs!="IMAGE") {
        if(sourceSrs.SetFromUserInput(sourceCrs.c_str())!=OGRERR_NONE) {
            error="invalid source coordinate reference system";
            return false;
        }
        coordinateTransform.reset(OGRCreateCoordinateTransformation(&sourceSrs,&targetSrs));
        if(!coordinateTransform) {
            error="cannot transform source coordinates to the image coordinate reference system";
            return false;
        }
    }

    std::ifstream input(inputPath);
    input.imbue(std::locale::classic());
    std::string line;
    if(!input||!std::getline(input,line)||line!="x,y") {
        error="invalid coordinate input file";
        return false;
    }
    std::ofstream output(outputPath);
    output.imbue(std::locale::classic());
    if(!output) {
        error="cannot create mapped coordinate file";
        return false;
    }
    output<<std::setprecision(15)<<"u,v\n";
    unsigned long long count=0;
    const double width=dataset->GetRasterXSize();
    const double height=dataset->GetRasterYSize();
    while(std::getline(input,line)) {
        std::istringstream values(line);
        values.imbue(std::locale::classic());
        double x=0,y=0;
        char comma=0;
        if(!(values>>x>>comma>>y)||comma!=','||!std::isfinite(x)||!std::isfinite(y)) {
            error="invalid coordinate row "+std::to_string(count+1);
            return false;
        }
        values>>std::ws;
        if(!values.eof()) {
            error="invalid coordinate row "+std::to_string(count+1);
            return false;
        }
        if(coordinateTransform&&!coordinateTransform->Transform(1,&x,&y)) {
            error="coordinate transformation failed at row "+std::to_string(count+1);
            return false;
        }
        double pixel=0,linePixel=0;
        GDALApplyGeoTransform(inverseTransform,x,y,&pixel,&linePixel);
        output<<pixel/width<<','<<linePixel/height<<'\n';
        ++count;
    }
    if(count==0) {
        error="coordinate input contains no points";
        return false;
    }
    if(!output) {
        error="failed while writing mapped coordinates";
        return false;
    }
    return true;
}

static void emit(osg::Geometry* g, const osg::Matrixd& m, const osg::Vec3d& origin, int lod,int sourceId,
                 std::ofstream& out, LandCoverMask* landCover,
                 unsigned long long& count,unsigned long long& excluded,unsigned long long& outsideImage) {
    const osg::Array* a = g->getVertexArray();
    std::vector<osg::Vec3d> v;
    if (auto vec3Array = dynamic_cast<const osg::Vec3Array*>(a)) {
        v.reserve(vec3Array->size()); for (const auto& q : *vec3Array) v.push_back(osg::Vec3d(q) * m + origin);
    } else if (auto vec3dArray = dynamic_cast<const osg::Vec3dArray*>(a)) {
        v.reserve(vec3dArray->size()); for (const auto& q : *vec3dArray) v.push_back(q * m + origin);
    } else return;

    for (unsigned int k=0; k<g->getNumPrimitiveSets(); ++k) {
        const osg::PrimitiveSet* ps = g->getPrimitiveSet(k);
        auto idx = [&](unsigned int i)->unsigned int { return ps->index(i); };
        const unsigned int n = ps->getNumIndices();
        auto point = [&](unsigned int j) {
            if (j >= v.size()) return;
            const auto& p=v[j];
            if(landCover) {
                const auto status=landCover->classify(p.x(),p.y());
                if(status!=LandCoverPointStatus::Keep) {
                    ++excluded;
                    if(status==LandCoverPointStatus::OutsideImage) ++outsideImage;
                    return;
                }
            }
            double boundaryDistance=-1.0,boundaryX=-1.0,boundaryY=-1.0;
            if(landCover)
                landCover->manualRegionBoundaryPoint(p.x(),p.y(),boundaryDistance,boundaryX,boundaryY);
            out << p.x() << ',' << p.y() << ',' << p.z() << ',' << lod << ','
                << sourceId << ',' << boundaryDistance << ',' << boundaryX << ',' << boundaryY
                << '\n'; ++count;
        };
        switch (ps->getMode()) {
        case GL_TRIANGLES:
            for(unsigned int i=0;i+2<n;i+=3){ point(idx(i)); point(idx(i+1)); point(idx(i+2)); } break;
        case GL_TRIANGLE_STRIP:
            for(unsigned int i=0;i+2<n;++i) {
                if(i%2==0){point(idx(i));point(idx(i+1));point(idx(i+2));}
                else {point(idx(i+1));point(idx(i));point(idx(i+2));}
            } break;
        case GL_TRIANGLE_FAN:
        case GL_POLYGON:
            for(unsigned int i=1;i+1<n;++i){point(idx(0));point(idx(i));point(idx(i+1));} break;
        case GL_QUADS:
            for(unsigned int i=0;i+3<n;i+=4){point(idx(i));point(idx(i+1));point(idx(i+2));point(idx(i));point(idx(i+2));point(idx(i+3));} break;
        default: break;
        }
    }
}
class Visitor : public osg::NodeVisitor {
public:
    Visitor(std::ofstream& o,int level,int source,const osg::Vec3d& offset,LandCoverMask* mask)
        :osg::NodeVisitor(TRAVERSE_ALL_CHILDREN),out(o),lod(level),sourceId(source),origin(offset),landCover(mask){}
    void apply(osg::Geode& geode) override {
        osg::Matrixd m=osg::computeLocalToWorld(getNodePath());
        for(unsigned int i=0;i<geode.getNumDrawables();++i)
            if(auto g=dynamic_cast<osg::Geometry*>(geode.getDrawable(i)))
                emit(g,m,origin,lod,sourceId,out,landCover,count,excluded,outsideImage);
        traverse(geode);
    }
    std::ofstream& out; int lod; int sourceId; osg::Vec3d origin; LandCoverMask* landCover;
    unsigned long long count=0,excluded=0,outsideImage=0;
};
struct PagedReference {
    fs::path path;
    osg::BoundingSphere bound;
};

#ifdef _WIN32
static bool decodeCodePage(const std::string& text,UINT codePage,DWORD flags,fs::path& result) {
    if(text.empty()) {
        result=fs::path();
        return true;
    }
    const int size=static_cast<int>(text.size());
    const int length=MultiByteToWideChar(codePage,flags,text.data(),size,nullptr,0);
    if(length<=0) return false;
    std::wstring wide(static_cast<std::size_t>(length),L'\0');
    MultiByteToWideChar(codePage,flags,text.data(),size,wide.data(),length);
    result=fs::path(wide);
    return true;
}
#endif

static std::vector<fs::path> pathCandidatesFromOsgString(const std::string& text) {
    std::vector<fs::path> candidates;
    if(text.empty()) {
        candidates.emplace_back();
        return candidates;
    }
#ifdef _WIN32
    const auto addCandidate=[&](const fs::path& candidate) {
        if(std::find(candidates.begin(),candidates.end(),candidate)==candidates.end())
            candidates.push_back(candidate);
    };
    fs::path decoded;
    if(decodeCodePage(text,CP_UTF8,MB_ERR_INVALID_CHARS,decoded)) addCandidate(decoded);
    if(decodeCodePage(text,CP_ACP,0,decoded)) addCandidate(decoded);
    if(CP_ACP!=936&&decodeCodePage(text,936,0,decoded)) addCandidate(decoded);
#endif
    if(candidates.empty()) candidates.push_back(fs::u8path(text));
    return candidates;
}

static fs::path resolvePagedChildPath(const fs::path& currentFile,
                                      const std::string& databasePath,
                                      const std::string& fileName) {
    const auto fileNameCandidates=pathCandidatesFromOsgString(fileName);
    const std::vector<fs::path> databaseCandidates=databasePath.empty()
        ?std::vector<fs::path>{fs::path()}
        :pathCandidatesFromOsgString(databasePath);
    std::vector<fs::path> candidates;
    const auto addCandidate=[&](const fs::path& candidate) {
        const fs::path normalized=candidate.lexically_normal();
        if(std::find(candidates.begin(),candidates.end(),normalized)==candidates.end())
            candidates.push_back(normalized);
    };
    const fs::path parent=currentFile.parent_path();
    fs::path companionName=currentFile.stem();
    companionName+=fs::path(L"_root_L0_X0_Y0");
    for(const auto& filePath:fileNameCandidates) {
        if(filePath.is_absolute()) {
            addCandidate(filePath);
            continue;
        }
        for(const auto& database:databaseCandidates) {
            if(!database.empty()) {
                const fs::path base=database.is_absolute()?database:parent/database;
                addCandidate(base/filePath);
            }
            addCandidate(parent/filePath);
        }
        addCandidate(parent/companionName/filePath.filename());
    }
    for(const auto& candidate:candidates)
        if(isRegularFile(candidate)) return candidate;
    return candidates.empty()?fs::path():candidates.front();
}

static void collectPagedReferences(const fs::path& currentFile,osg::Node* node,
                                   std::vector<PagedReference>& references) {
    if(!node) return;
    if(auto* paged=dynamic_cast<osg::PagedLOD*>(node)) {
        const auto& databasePath=paged->getDatabasePath();
        for(unsigned int i=0;i<paged->getNumFileNames();++i) {
            const auto& fileName=paged->getFileName(i);
            if(fileName.empty()) continue;
            fs::path child=resolvePagedChildPath(currentFile,databasePath,fileName);
            if(lowercaseFileExtension(child)!=".osgb") continue;
            references.push_back({child,paged->getBound()});
        }
    }
    if(auto* group=dynamic_cast<osg::Group*>(node)) {
        for(unsigned int i=0;i<group->getNumChildren();++i)
            collectPagedReferences(currentFile,group->getChild(i),references);
    }
}

static int extractSingleOsgb(const fs::path& inputPath,const fs::path& csvPath,
                             const Metadata& metadata,LandCoverMask* landCover) {
    std::ofstream out(csvPath,std::ios::binary);
    if(!out) {
        std::cerr<<"Cannot create CSV\n";
        return 4;
    }
    out.precision(12);
    out<<"x,y,z,lod,source,boundary_distance,boundary_x,boundary_y\n";
    osg::ref_ptr<osg::Node> rootNode=osgDB::readRefNodeFile(inputPath.u8string());
    int rootLod=0;
    const bool rootHasMarker=getLod(inputPath.filename().u8string(),rootLod);
    if(!rootNode) {
        const int failedLod=rootHasMarker?rootLod:24;
        std::cerr<<"READ_FAILED,L"<<failedLod<<","<<inputPath.u8string()<<"\n";
        std::cerr<<"SUMMARY,files=1,loaded=0,triangle_vertices=0,landcover_excluded=0,outside_image=0,failed=1\n";
        return 5;
    }
    std::vector<PagedReference> rootReferences;
    collectPagedReferences(inputPath,rootNode.get(),rootReferences);
    const bool hasExternalTiles=std::any_of(rootReferences.begin(),rootReferences.end(),
        [](const PagedReference& reference){return isRegularFile(reference.path);});
    unsigned long long loaded=0,failed=0,total=0,excluded=0,outsideImage=0;
    int sourceId=0;
    if(!hasExternalTiles) {
        if(!rootHasMarker) {
            rootLod=24;
            std::cerr<<"LOD_UNKNOWN,Selected OSGB filename has no _L0_ through _L24_ marker; using level 24\n";
        }
        if(!rootReferences.empty())
            std::cerr<<"PAGED_FALLBACK,referenced external OSGB tiles not found; processing selected file only\n";
        ++loaded;
        Visitor visitor(out,rootLod,sourceId,metadata.origin,landCover);
        rootNode->accept(visitor);
        total+=visitor.count; excluded+=visitor.excluded; outsideImage+=visitor.outsideImage;
        std::cerr<<"OK,L"<<rootLod<<","<<inputPath.filename().u8string()<<","<<visitor.count
                 <<",landcover_excluded="<<visitor.excluded<<",outside_image="<<visitor.outsideImage<<"\n";
        std::cerr<<"SUMMARY,files=1,loaded=1,triangle_vertices="<<total
                 <<",landcover_excluded="<<excluded<<",outside_image="<<outsideImage<<",failed=0\n";
        return 0;
    }
    if(!rootHasMarker) rootLod=0;
    std::cerr<<"PAGED_TREE,following external PagedLOD OSGB tiles\n";
    std::set<std::wstring> visited;
    std::function<void(const fs::path&,int,osg::ref_ptr<osg::Node>)> processFile;
    processFile=[&](const fs::path& path,int fileLod,osg::ref_ptr<osg::Node> node) {
        const std::wstring key=path.lexically_normal().wstring();
        if(!visited.insert(key).second) return;
        if(!node) {
            node=osgDB::readRefNodeFile(path.u8string());
            if(!node) {
                std::cerr<<"READ_FAILED,L"<<fileLod<<","<<path.u8string()<<"\n";
                ++failed;
                return;
            }
        }
        ++loaded;
        const int currentSource=sourceId++;
        Visitor visitor(out,fileLod,currentSource,metadata.origin,landCover);
        node->accept(visitor);
        total+=visitor.count; excluded+=visitor.excluded; outsideImage+=visitor.outsideImage;
        std::cerr<<"OK,L"<<fileLod<<","<<path.filename().u8string()<<","<<visitor.count
                 <<",landcover_excluded="<<visitor.excluded<<",outside_image="<<visitor.outsideImage<<"\n";
        std::vector<PagedReference> references;
        collectPagedReferences(path,node.get(),references);
        for(const auto& reference:references) {
            if(landCover&&!landCover->mayIntersect(reference.bound,metadata.origin)) continue;
            if(!isRegularFile(reference.path)) {
                std::cerr<<"PAGED_REF_MISSING,"<<reference.path.u8string()<<"\n";
                ++failed;
                continue;
            }
            int childLod=std::min(24,fileLod+1);
            if(!getLod(reference.path.filename().u8string(),childLod))
                std::cerr<<"LOD_UNKNOWN,External OSGB filename has no _L0_ through _L24_ marker; using level "
                         <<childLod<<"\n";
            processFile(reference.path,childLod,osg::ref_ptr<osg::Node>());
        }
    };
    processFile(inputPath,rootLod,rootNode);
    std::cerr<<"SUMMARY,files="<<(loaded+failed)<<",loaded="<<loaded<<",triangle_vertices="<<total
             <<",landcover_excluded="<<excluded<<",outside_image="<<outsideImage<<",failed="<<failed<<"\n";
    return loaded==0?5:0;
}

#ifdef _WIN32
static int runEngine(int argc,wchar_t** argv) {
#else
static int runEngine(int argc,char** argv) {
#endif
    const fs::path executableDir=fs::absolute(fs::path(argv[0])).parent_path();
    configureGdalData(executableDir);
    if(argc>=2&&fs::path(argv[1])==fs::path("--map-coordinates")) {
        if(argc!=6) {
            std::cerr<<"Usage: osgb2cass_engine --map-coordinates <image.tif> <IMAGE|EPSG:4326> <input.csv> <output.csv>\n";
            return 2;
        }
        try {
#ifdef _WIN32
            const std::wstring sourceCrsArgument(argv[3]);
            const std::string sourceCrs=sourceCrsArgument==L"IMAGE"?"IMAGE":"EPSG:4326";
#else
            const std::string sourceCrs(argv[3]);
#endif
            std::string error;
            if(!mapImageCoordinates(fs::path(argv[2]),sourceCrs,fs::path(argv[4]),fs::path(argv[5]),error)) {
                std::cerr<<"COORDINATE_MAPPING_ERROR,"<<error<<"\n";
                return 9;
            }
            std::cout<<"COORDINATES_MAPPED\n";
            return 0;
        } catch(const std::exception& ex) {
            std::cerr<<"COORDINATE_MAPPING_ERROR,"<<ex.what()<<"\n";
            return 9;
        }
    }
    if(argc==3&&fs::path(argv[1])==fs::path("--image-info")) {
        GDALAllRegister();
        auto* rawDataset=static_cast<GDALDataset*>(GDALOpen(fs::path(argv[2]).u8string().c_str(),GA_ReadOnly));
        if(!rawDataset) {
            std::cerr<<"IMAGE_INFO_ERROR,"<<CPLGetLastErrorMsg()<<"\n";
            return 10;
        }
        std::unique_ptr<GDALDataset,void(*)(GDALDataset*)> dataset(rawDataset,[](GDALDataset* p){GDALClose(p);});
        std::cout<<"IMAGE_INFO,"<<dataset->GetRasterXSize()<<","<<dataset->GetRasterYSize()
                 <<","<<dataset->GetRasterCount()<<"\n";
        return 0;
    }
    if(argc==4&&fs::path(argv[1])==fs::path("--view-server")) {
        try {
            return runViewServer(fs::path(argv[2]),fs::path(argv[3]));
        } catch(const std::exception& ex) {
            std::cout<<"VIEW_SERVER_ERROR,"<<neutralizeProtocolText(ex.what())<<"\n"<<std::flush;
            return 11;
        }
    }
    if(argc>=2&&fs::path(argv[1])==fs::path("--preview")) {
        if(argc!=6) {
            std::cerr<<"Usage: osgb2cass_engine --preview <image.tif> <preview.png|preview.bmp> <max-width> <max-height>\n";
            return 2;
        }
        try {
#ifdef _WIN32
            const int maxWidth=std::stoi(std::wstring(argv[4]));
            const int maxHeight=std::stoi(std::wstring(argv[5]));
#else
            const int maxWidth=std::stoi(std::string(argv[4]));
            const int maxHeight=std::stoi(std::string(argv[5]));
#endif
            std::string error;
            const fs::path sourcePath(argv[2]);
            const fs::path previewPath(argv[3]);
            const bool bmpOutput=lowercaseFileExtension(previewPath)==".bmp";
            const bool created=bmpOutput
                ?createPreviewBmp(sourcePath,previewPath,error)
                :createGeoTiffPreview(sourcePath,previewPath,maxWidth,maxHeight,error);
            if(!created) {
                std::cerr<<"PREVIEW_ERROR,"<<error<<"\n";
                return 8;
            }
            std::cout<<"PREVIEW_CREATED\n";
            return 0;
        } catch(const std::exception& ex) {
            std::cerr<<"PREVIEW_ERROR,"<<ex.what()<<"\n";
            return 8;
        }
    }
    if(argc<3||argc>8||argc==6||argc==7) {
        std::cerr<<"Usage: osgb2cass_engine <folder|file.osgb> <triangles.csv> [landcover.tif [regions.csv [crest-lines.csv interval stations.csv]]]\n";
        return 2;
    }
    const fs::path inputPath=fs::absolute(fs::path(argv[1]));
    const bool singleFile=isRegularFile(inputPath);
    if(!singleFile&&!isDirectory(inputPath)) {
        std::cerr<<"Input folder or OSGB file not found\n";
        return 2;
    }
    if(singleFile) {
        std::string extension=inputPath.extension().string();
        std::transform(extension.begin(),extension.end(),extension.begin(),
            [](unsigned char ch){return static_cast<char>(std::tolower(ch));});
        if(extension!=".osgb") {
            std::cerr<<"Input file must have an .osgb extension\n";
            return 2;
        }
    }
    Metadata metadata;
    std::string metadataError;
    bool metadataMissing=false;
    if(!readMetadata(inputPath,metadata,metadataError,metadataMissing)) {
        if(!metadataMissing) {
            std::cerr<<"METADATA_ERROR,"<<metadataError<<"\n";
            return 6;
        }
        metadata.path.clear();
        metadata.origin.set(0,0,0);
        if(argc>=4) {
            std::string imageSrsError;
            if(!readImageCoordinateSystem(fs::path(argv[3]),metadata.srs,imageSrsError)) {
                std::cerr<<"METADATA_ERROR,"<<metadataError<<"; "<<imageSrsError<<"\n";
                return 6;
            }
            std::cerr<<"METADATA_FALLBACK,"<<metadataError
                     <<"; using image coordinate system "<<metadata.srs
                     <<" and SRSOrigin 0,0,0\n";
        } else {
            metadata.srs="LOCAL_CS";
            std::cerr<<"METADATA_FALLBACK,"<<metadataError
                     <<"; using SRSOrigin 0,0,0 without imagery\n";
        }
    }
    std::cerr<<"COORDINATE_SYSTEM,"<<metadata.srs<<"\n";
    std::cerr<<std::fixed<<std::setprecision(6)
             <<"SRS_ORIGIN_APPLIED,"<<metadata.origin.x()<<","<<metadata.origin.y()<<","<<metadata.origin.z()
             <<std::defaultfloat<<"\n";
    LandCoverMask landCover;
    LandCoverMask* landCoverPtr=nullptr;
    if(argc>=4) {
        std::string imageError;
        const fs::path manualRegionsPath=argc>=5?fs::path(argv[4]):fs::path();
        if(!landCover.load(fs::path(argv[3]),metadata.srs,manualRegionsPath,imageError)) {
            std::cerr<<"LANDCOVER_ERROR,"<<imageError<<"\n";
            return 7;
        }
        landCoverPtr=&landCover;
        if(argc==8) {
            double interval=0;
            try {
#ifdef _WIN32
                const std::wstring intervalText(argv[6]);
#else
                const std::string intervalText(argv[6]);
#endif
                std::size_t parsedLength=0;
                interval=std::stod(intervalText,&parsedLength);
                if(parsedLength!=intervalText.size()||!std::isfinite(interval)||interval<=0)
                    throw std::invalid_argument("invalid interval");
            } catch(const std::exception&) {
                std::cerr<<"CREST_LINE_ERROR,spacing must be a positive number\n";
                return 7;
            }
            std::string crestLineError;
            if(!landCover.writeCrestStations(fs::path(argv[5]),interval,fs::path(argv[7]),crestLineError)) {
                std::cerr<<"CREST_LINE_ERROR,"<<crestLineError<<"\n";
                return 7;
            }
        }
    }
    const fs::path pluginDir=executableDir/"plugins"/
        ("osgPlugins-"+std::to_string(OPENSCENEGRAPH_MAJOR_VERSION)+"."+
         std::to_string(OPENSCENEGRAPH_MINOR_VERSION)+"."+
         std::to_string(OPENSCENEGRAPH_PATCH_VERSION));
    if(isDirectory(pluginDir))
        osgDB::Registry::instance()->getLibraryFilePathList().push_back(pluginDir.string());
    else
        std::cerr<<"PLUGIN_DIR_NOT_FOUND,"<<pluginDir.string()<<"\n";
    if(singleFile)
        return extractSingleOsgb(inputPath,fs::path(argv[2]),metadata,landCoverPtr);
    struct InputFile { fs::path path; int lod; };
    std::vector<InputFile> files;
    const auto addInputFile=[&](const fs::path& path) {
        std::string extension=path.extension().string();
        std::transform(extension.begin(),extension.end(),extension.begin(),
            [](unsigned char ch){return static_cast<char>(std::tolower(ch));});
        if(extension!=".osgb") return;
        const std::string name=path.filename().string();
        int lod=0;
        if(!getLod(name,lod)) {
            if(!singleFile) return;
            lod=24;
            std::cerr<<"LOD_UNKNOWN,Selected OSGB filename has no _L0_ through _L24_ marker; using level 24\n";
        }
        files.push_back({path,lod});
    };
    if(singleFile) {
        addInputFile(inputPath);
        if(files.empty()) return 3;
    } else {
        std::error_code scanError;
        fs::recursive_directory_iterator iterator(inputPath,
            fs::directory_options::skip_permission_denied,scanError);
        if(scanError) {
            std::cerr<<"INPUT_SCAN_ERROR,"<<scanError.message()<<"\n";
            return 3;
        }
        const fs::recursive_directory_iterator end;
        while(iterator!=end) {
            const auto& entry=*iterator;
            std::error_code entryError;
            if(entry.is_regular_file(entryError)&&!entryError) addInputFile(entry.path());
            iterator.increment(scanError);
            if(scanError) {
                std::cerr<<"INPUT_SCAN_ERROR,"<<scanError.message()<<"\n";
                return 3;
            }
        }
    }
    std::sort(files.begin(),files.end(),[](const InputFile& a,const InputFile& b) {
        if(a.lod!=b.lod) return a.lod>b.lod;
        return a.path<b.path;
    });
    if(files.empty()){std::cerr<<"No L0-L24 OSGB files found\n";return 3;}
    std::ofstream out(fs::path(argv[2]),std::ios::binary); if(!out){std::cerr<<"Cannot create CSV\n";return 4;}
    out.precision(12); unsigned long long total=0,excluded=0,outsideImage=0,loaded=0,failed=0;
    out<<"x,y,z,lod,source,boundary_distance,boundary_x,boundary_y\n";
    for(std::size_t sourceId=0;sourceId<files.size();++sourceId){
        const auto& f=files[sourceId];
        osg::ref_ptr<osg::Node> node=osgDB::readRefNodeFile(f.path.u8string());
        if(!node){std::cerr<<"READ_FAILED,L"<<f.lod<<","<<f.path.string()<<"\n";++failed;continue;}
        ++loaded;
        Visitor v(out,f.lod,static_cast<int>(sourceId),metadata.origin,landCoverPtr); node->accept(v);
        total+=v.count; excluded+=v.excluded; outsideImage+=v.outsideImage;
        std::cerr<<"OK,L"<<f.lod<<","<<f.path.filename().string()<<","<<v.count
                 <<",landcover_excluded="<<v.excluded<<",outside_image="<<v.outsideImage<<"\n";
    }
    std::cerr<<"SUMMARY,files="<<files.size()<<",loaded="<<loaded<<",triangle_vertices="<<total
             <<",landcover_excluded="<<excluded<<",outside_image="<<outsideImage<<",failed="<<failed<<"\n";
    return loaded==0?5:0;
}

#ifdef _WIN32
int wmain(int argc,wchar_t** argv) {
#else
int main(int argc,char** argv) {
#endif
    try {
        return runEngine(argc,argv);
    } catch(const std::exception& ex) {
        std::cerr<<"ENGINE_ERROR,"<<ex.what()<<"\n";
        return 12;
    } catch(...) {
        std::cerr<<"ENGINE_ERROR,unknown exception\n";
        return 12;
    }
}
